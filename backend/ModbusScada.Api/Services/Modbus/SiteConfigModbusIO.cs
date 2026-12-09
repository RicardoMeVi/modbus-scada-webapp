using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using ModbusScada.Api.Models;
using NModbus;

namespace ModbusScada.Api.Services.Modbus;

// Traduce entre las columnas fijas de Dispositivo (Rfc, Nsm, SmsNumero,
// etc.) y los registros Modbus reales del UTD, usando SiteRegisterMap. La
// lectura alimenta la base de datos como caché; la escritura relee para
// confirmar en tres momentos -- al toque (EscribirCampoAsync), corto
// después (EsperaCorta, todavía sincrónico, adentro de EscribirCamposAsync)
// y de nuevo más tarde en segundo plano (EsperaLarga, ver
// RealSiteConfigWriter.RevisarDespuesAsync) -- porque confirmado con
// hardware real que una sola relectura inmediata puede dar un falso
// positivo si el equipo revierte el valor poco después. Best-effort por
// campo -- uno que falle no aborta los demás, pero el bool que devuelve
// EscribirCamposAsync es lo que el controller usa para decidir si persiste
// algo (ver DispositivosController: todo o nada).
public static class SiteConfigModbusIO
{
    // Candidato pendiente de confirmar por dispositivo, para
    // VerificarCambioDeContrasenaAsync -- ver comentario ahí. En memoria
    // nomás (no en la base): si el backend se reinicia justo en el medio,
    // como mucho se pierde el candidato pendiente y hace falta un ciclo
    // más para confirmar un cambio real hecho en la UTD -- no hay nada
    // crítico que perder.
    private static readonly Dictionary<int, uint> _candidatosContrasena = new();

    // ContrasenaUtd ocupa 2 registros consecutivos (249=palabra baja,
    // 250=palabra alta) -- ver comentario en SiteRegisterMap sobre cómo se
    // dedujo este orden. Estos dos helpers son los únicos que conocen ese
    // orden; todo el resto del archivo pasa por acá en vez de armar el
    // uint a mano.
    private static uint CombinarUInt32(ushort bajo, ushort alto) => ((uint)alto << 16) | bajo;

    private static (ushort Bajo, ushort Alto) DescomponerUInt32(uint valor) => ((ushort)(valor & 0xFFFF), (ushort)(valor >> 16));

    // ContrasenaUtd está marcada ExcluirDeSondeoPasivo (no la toca
    // LeerCamposAsync) porque también es el PIN de acceso a la app -- un
    // valor corrupto aceptado de una sola lectura dejaba al usuario
    // afuera. Pero el usuario SÍ quiere que un cambio hecho directo en el
    // menú físico de la UTD (sin pasar por la app) eventualmente se
    // refleje acá. Esta función concilia ambas cosas: exige ver el MISMO
    // valor distinto dos ciclos seguidos antes de aceptarlo como un
    // cambio real -- un glitch aislado de comunicación prácticamente
    // nunca se repite idéntico dos veces seguidas, a diferencia de un
    // cambio deliberado (que se mantiene estable hasta el próximo cambio).
    public static async Task VerificarCambioDeContrasenaAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        var campo = SiteRegisterMap.Campos.First(c => c.Propiedad == nameof(Dispositivo.ContrasenaUtd));

        uint leido;
        try
        {
            var registros = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, (ushort)campo.LongitudRegistros);
            leido = CombinarUInt32(registros[0], registros[1]);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo leer Contraseña UTD (dirección {Direccion}) del dispositivo {Nombre}",
                campo.Direccion, dispositivo.Nombre);
            return;
        }

        if (dispositivo.ContrasenaUtd is not null
            && uint.TryParse(dispositivo.ContrasenaUtd, out var actual)
            && actual == leido)
        {
            _candidatosContrasena.Remove(dispositivo.Id);
            return; // sigue igual que lo que ya tenemos -- nada que hacer
        }

        if (_candidatosContrasena.TryGetValue(dispositivo.Id, out var candidatoAnterior) && candidatoAnterior == leido)
        {
            // Mismo valor distinto dos veces seguidas: se acepta como
            // cambio real hecho en la UTD.
            dispositivo.ContrasenaUtd = leido.ToString();
            _candidatosContrasena.Remove(dispositivo.Id);
            logger.LogInformation(
                "Contraseña UTD del dispositivo {Nombre} actualizada -- cambio confirmado directo en el equipo.",
                dispositivo.Nombre);
        }
        else
        {
            // Primera vez que se ve este valor distinto -- todavía no se
            // acepta, se guarda como candidato para el próximo ciclo. Log
            // a propósito (investigación en curso): para reconstruir en el
            // archivo de log, con hora exacta, qué vio cada ciclo del
            // sondeo -- si un valor recién escrito por la app aparece acá
            // como candidato y después nunca se confirma, es la prueba de
            // que revirtió antes del siguiente ciclo (~5s).
            logger.LogInformation(
                "ContrasenaUtd[{Dispositivo}]: sondeo de fondo vio {Leido} (actual confirmado: {Actual}) -- candidato nuevo, falta ver si se repite el próximo ciclo.",
                dispositivo.Nombre, leido, dispositivo.ContrasenaUtd ?? "null");
            _candidatosContrasena[dispositivo.Id] = leido;
        }
    }

    // Dos reconfirmaciones, no una -- para no elegir entre "rápido" y
    // "confiable": una corta y sincrónica (adentro de EscribirCamposAsync,
    // el usuario espera esto) que atrapa la mayoría de los reverts sin
    // sentirse lenta, y otra más larga que corre en segundo plano después
    // de responder (ver RealSiteConfigWriter.RevisarDespuesAsync) para
    // atrapar los más lentos, avisando aparte si algo se escapa de la
    // corta. Los tiempos son un margen de seguridad sobre lo observado con
    // hardware real (Contraseña UTD y Hora/Minuto de FTP revierten en
    // menos de un segundo), no una medición precisa.
    private static readonly TimeSpan EsperaCorta = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan EsperaLarga = TimeSpan.FromMilliseconds(1700);

    // Replica el flujo del Interrogador original (ver comentario de
    // SiteRegisterMap.RegistroControlEscritura): toma el control antes de
    // escribir y lo devuelve a la UTD al terminar, pase lo que pase --
    // "entrar/salir de Unidad de Verificación" acá es cada guardado, no
    // una sesión larga. Si ni siquiera se puede tomar el control, no tiene
    // sentido intentar escribir ningún campo (fallarían todos igual).
    // Devuelve (Exito, CamposAVigilar): CamposAVigilar son los campos que
    // pasaron la reconfirmación corta y quedan candidatos para la revisión
    // demorada en segundo plano (RealSiteConfigWriter.RevisarDespuesAsync)
    // -- vacío si hubo error (ya se sabe que falló) o si no había nada que
    // escribir.
    public static async Task<(bool Exito, IReadOnlyList<string> CamposAVigilar)> EscribirCamposAsync(
        IModbusMaster master, Dispositivo dispositivo, IReadOnlySet<string> camposModificados, ILogger logger)
    {
        // Si no cambió nada, no hay nada que escribir -- ni vale la pena
        // tomar el control de escritura para no hacer nada con él.
        if (camposModificados.Count == 0)
        {
            return (true, Array.Empty<string>());
        }

        if (!await TomarControlEscrituraAsync(master, dispositivo, logger))
        {
            return (false, Array.Empty<string>());
        }

        try
        {
            bool huboError = false;
            var camposParaReconfirmar = new List<CampoSitio>();

            foreach (var campo in SiteRegisterMap.Campos)
            {
                if (!camposModificados.Contains(campo.Propiedad))
                {
                    continue; // el usuario no tocó este campo -- no se reescribe
                }

                var propiedad = typeof(Dispositivo).GetProperty(campo.Propiedad)!;
                if (propiedad.GetValue(dispositivo) is null)
                {
                    continue; // nada configurado -- no hay nada que escribir ni reconfirmar
                }

                try
                {
                    // ContrasenaUtd ya NO queda afuera de la reconfirmación:
                    // con la secuencia de reafirmar+nuevo (EscribirContrasenaUtdAsync)
                    // persiste la gran mayoría de las veces (confirmado con
                    // hardware real, ~9 de cada 10) -- la falla ocasional que
                    // queda es exactamente el patrón "confirma al toque pero
                    // revierte después" que esta reconfirmación existe para
                    // atrapar, así que tiene sentido incluirla como cualquier
                    // otro campo en vez de excluirla.
                    if (campo.Propiedad == nameof(Dispositivo.ContrasenaUtd))
                    {
                        await EscribirContrasenaUtdAsync(master, dispositivo, campo, logger);
                    }
                    else
                    {
                        await EscribirCampoAsync(master, dispositivo, campo);
                    }

                    camposParaReconfirmar.Add(campo);
                }
                catch (Exception ex)
                {
                    huboError = true;
                    logger.LogWarning(ex, "No se pudo escribir '{Campo}' (dirección {Direccion}) en el dispositivo {Nombre}",
                        campo.Propiedad, campo.Direccion, dispositivo.Nombre);
                }
            }

            if (huboError || camposParaReconfirmar.Count == 0)
            {
                return (!huboError, Array.Empty<string>());
            }

            // La escritura+relectura inmediata de EscribirCampoAsync puede
            // dar un falso positivo: confirmado con hardware real que un
            // valor puede "flashear" el nuevo dato un instante y revertir
            // al viejo poco después (visto primero con Contraseña UTD, y
            // reproducido después con Hora/Minuto de envío automático de
            // FTP -- un campo sin ninguna relación con el anterior, así
            // que el problema no es específico de un registro puntual).
            // Se espera un poco (corto, esto todavía es sincrónico) y se
            // relee de nuevo antes de dar el guardado por bueno -- el resto
            // del margen de seguridad lo cubre la revisión demorada en
            // segundo plano del llamador, no acá.
            await Task.Delay(EsperaCorta);

            var camposAVigilar = new List<string>();
            foreach (var campo in camposParaReconfirmar)
            {
                try
                {
                    await ConfirmarCampoAsync(master, dispositivo, campo);
                    camposAVigilar.Add(campo.Propiedad);
                }
                catch (Exception ex)
                {
                    huboError = true;
                    logger.LogWarning(ex, "'{Campo}' (dirección {Direccion}) no se sostuvo pasado un instante en el dispositivo {Nombre}",
                        campo.Propiedad, campo.Direccion, dispositivo.Nombre);
                }
            }

            return (!huboError, huboError ? Array.Empty<string>() : camposAVigilar);
        }
        finally
        {
            await DevolverControlEscrituraAsync(master, dispositivo, logger);
        }
    }

    // Revisión demorada: relee los campos que ya pasaron la reconfirmación
    // corta, pasado más tiempo (ver RealSiteConfigWriter.RevisarDespuesAsync,
    // que llama esto en segundo plano, con su propia conexión y candado,
    // después de ya haber respondido al usuario). Devuelve los que NO se
    // sostuvieron, para que el llamador decida cómo avisar.
    public static async Task<IReadOnlyList<string>> RevisarCamposAsync(
        IModbusMaster master, Dispositivo dispositivo, IReadOnlyCollection<string> campos, ILogger logger)
    {
        var fallidos = new List<string>();

        foreach (var nombrePropiedad in campos)
        {
            var campo = SiteRegisterMap.Campos.FirstOrDefault(c => c.Propiedad == nombrePropiedad);
            if (campo is null)
            {
                continue;
            }

            try
            {
                await ConfirmarCampoAsync(master, dispositivo, campo);
            }
            catch (Exception ex)
            {
                fallidos.Add(nombrePropiedad);
                logger.LogWarning(ex, "'{Campo}' (dirección {Direccion}) no se sostuvo en la revisión demorada del dispositivo {Nombre}",
                    nombrePropiedad, campo.Direccion, dispositivo.Nombre);
            }
        }

        return fallidos;
    }

    // Escribe 1 y relee para confirmar -- igual que con cualquier campo de
    // datos, un ACK a nivel protocolo no garantiza que haya quedado
    // grabado. Si no confirma, no tiene caso intentar escribir los campos:
    // la UTD todavía tiene el control y los pisaría igual que antes de
    // conocer este registro.
    //
    // Public (no solo para EscribirCamposAsync de acá abajo): RealModbusWriter
    // también lo usa para Fecha/Hora y el control genérico de registros
    // (RegistroControl.jsx) -- esas escrituras pasaban por afuera de este
    // candado y corrían el mismo riesgo de "confirma al toque pero revierte"
    // que ya se había resuelto acá para Datos del sitio/SMS/FTP.
    public static async Task<bool> TomarControlEscrituraAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        try
        {
            await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroControlEscritura, 1);

            // A diferencia de EscribirCampoAsync/DispararEnvioAsync, acá se
            // releía sin esperar nada -- a diferencia de esos dos, no tenía
            // el mismo EsperaCorta antes de confirmar. Mismo patrón de
            // carrera que ya se conocía en este archivo (confirma al toque
            // pero revierte después), solo que en la dirección contraria:
            // a veces la UTD todavía no terminó de aplicar la escritura en
            // el instante exacto de la relectura, así que parece que no
            // tomó el control aunque un instante después sí lo hace --
            // reportado con hardware real: el envío de FTP terminaba
            // pasando igual (confirmado revisando la bitácora física de la
            // UTD) aunque la app avisara "el equipo no confirmó el envío".
            // Una relectura más, después de la misma espera corta que usa
            // el resto del archivo, alcanza para no descartar un control
            // que en realidad sí se tomó.
            var leido = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroControlEscritura, 1);
            if (leido[0] != 1)
            {
                await Task.Delay(EsperaCorta);
                leido = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroControlEscritura, 1);
            }

            if (leido[0] != 1)
            {
                logger.LogWarning(
                    "No se pudo tomar el control de escritura del dispositivo {Nombre}: el registro {Direccion} quedó en {Valor}, no en 1.",
                    dispositivo.Nombre, SiteRegisterMap.RegistroControlEscritura, leido[0]);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo escribir el registro de control de escritura ({Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.RegistroControlEscritura, dispositivo.Nombre);
            return false;
        }
    }

    // Best-effort: si esto falla (ej. el equipo se desconectó justo
    // después de escribir los campos), no hay mucho más que hacer acá --
    // ya se registra el warning, y el próximo guardado vuelve a intentar
    // tomar el control desde cero. Public por el mismo motivo que
    // TomarControlEscrituraAsync arriba.
    //
    // Si hay una sesión de escritura sostenida para este dispositivo (ver
    // IniciarSesionEscrituraAsync más abajo), esta llamada no suelta nada
    // -- el candado queda tomado hasta que la sesión termine de verdad
    // (TerminarSesionEscrituraAsync). Así, una escritura puntual (Datos
    // del sitio, FTP, Fecha/Hora, etc.) que ocurra DURANTE una sesión no
    // le pisa el candado a la sesión al salir.
    public static async Task DevolverControlEscrituraAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        if (_sesionesActivas.ContainsKey(dispositivo.Id))
        {
            return;
        }

        await DevolverControlEscrituraRealAsync(master, dispositivo, logger);
    }

    private static async Task DevolverControlEscrituraRealAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        try
        {
            await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroControlEscritura, 0);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo devolver el control de escritura a la UTD (registro {Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.RegistroControlEscritura, dispositivo.Nombre);
        }
    }

    // Sesión de escritura sostenida -- a pedido (2026-10-12): calca el
    // mismo patrón que el equipo físico ("Unidad de Verificación"), pero a
    // nivel de toda la sesión autenticada en vez de por-escritura puntual.
    // Se toma el candado una vez al validar el PIN (VerificacionController)
    // y se sostiene mientras el técnico sigue en el Panel -- cada escritura
    // individual durante ese tramo (ver DevolverControlEscrituraAsync de
    // arriba) deja el candado como está en vez de soltarlo. Se suelta de
    // verdad recién cuando el técnico vuelve a la pantalla de inicio
    // (TerminarSesionEscrituraAsync) o, como respaldo, al apagar la app
    // (ver Program.cs). Confirmado con hardware real que sostener el
    // candado así alcanza para que Mes/Hora/Minutos/Segundos de Fecha/Hora
    // se sostengan de verdad en vez de revertir solos. Nota 2026-12-09:
    // esto ya NO describe a Día -- confirmado con hardware real que Día
    // persiste igual que los demás. Año sigue siendo el único que revierte
    // CUANDO LO ESCRIBE ESTA APP. Importante: probado con el Interrogador
    // Kinco original (el aparato físico, no esta app) conectado directo a
    // la UTD real, y ahí el cambio de Año SÍ se sostiene -- esto descarta
    // que sea una falla de hardware/RTC o del macro fecha_hora.c (que de
    // por sí ya se veía simétrico para los 6 campos). El problema está en
    // algo que esta app manda distinto por Modbus respecto a lo que manda
    // el Interrogador Kinco -- pendiente capturar/comparar la secuencia
    // exacta de escrituras de ambos para encontrar la diferencia (ver
    // CONTEXTO-ANIO-2026-12-08.txt).
    private static readonly ConcurrentDictionary<int, bool> _sesionesActivas = new();

    public static async Task<bool> IniciarSesionEscrituraAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        var tomado = await TomarControlEscrituraAsync(master, dispositivo, logger);
        if (tomado)
        {
            _sesionesActivas[dispositivo.Id] = true;
        }

        return tomado;
    }

    public static async Task TerminarSesionEscrituraAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        _sesionesActivas.TryRemove(dispositivo.Id, out _);
        await DevolverControlEscrituraRealAsync(master, dispositivo, logger);
    }

    public static bool HaySesionActiva(int dispositivoId) => _sesionesActivas.ContainsKey(dispositivoId);

    // SIN USAR -- versión intermedia descartada. Pulsaba el Coil 11 DESPUÉS
    // de escribir el campo (prender, pausa, apagar), sin tocar el registro
    // 716, imitando el pulso de EnvioSMS/EnvioFTP. Reemplazada por el par
    // Entrar/SalirModoEdicionFechaHoraAsync de abajo, que SÍ están en uso
    // (ver RealModbusWriter.EntrarModoEdicionFechaHoraAsync/
    // GuardarFechaHoraAsync, v3): el usuario confirmó que en el equipo
    // físico real el botón "Modificar"→"OK" se sostiene hasta que se
    // aprieta "OK", no un pulso corto -- y que la macro Kinco liga ese
    // texto al registro 716, no solo al Coil 11 (ver comentario grande en
    // SiteRegisterMap.RegistroModoEdicionFechaHora).
    public static async Task PulsarModificarFechaHoraAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        try
        {
            await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.CoilModificarFechaHora, true);
            await Task.Delay(EsperaCorta);
            await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.CoilModificarFechaHora, false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo pulsar el Coil 'Modificar' Fecha/Hora ({Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.CoilModificarFechaHora, dispositivo.Nombre);
        }
    }

    // EN USO (v3) -- llamado desde RealModbusWriter.EntrarModoEdicionFechaHoraAsync
    // (botón "Modificar" de la app). El switch "Modificar" de esa pantalla
    // en el proyecto Kinco (Coil 11) hace que una macro ponga el Holding
    // Register 716 en 0 al entrar y en 1 al salir (ver comentario grande en
    // SiteRegisterMap junto a RegistroModoEdicionFechaHora). Esto envuelve
    // toda la sesión de edición de Fecha/Hora (prender acá, escribir los
    // campos en GuardarFechaHoraAsync, apagar en SalirModoEdicionFechaHoraAsync)
    // sostenido, replicando que en el equipo físico real el botón se queda
    // en "OK" hasta que se aprieta "OK" -- no un pulso corto.
    //
    // OJO: esto por sí solo NO alcanza para que un cambio de Fecha/Hora
    // persista contra la UTD real -- el PLC re-escribe los registros de
    // Fecha/Hora (ver FechaHoraRegistros.Mapa) con su reloj real cada ciclo
    // y pisa lo que mandemos (probado a fondo: los valores revierten a la
    // fecha/hora actual en ~1-2s). En
    // el simulador de Kinco sí persiste, así que la parte HMI está bien;
    // falta que en la UTD saquen esa condición del PLC. Best-effort a
    // propósito -- si 716 no responde, no aborta la escritura del campo.
    public static async Task EntrarModoEdicionFechaHoraAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        // Coil 11 primero (replica el toque físico real del switch
        // "Modificar" -- ver comentario en SiteRegisterMap.CoilModificarFechaHora
        // sobre por qué se escriben los dos), registro 716 después para no
        // depender de que la macro ya haya corrido su ciclo.
        try
        {
            await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.CoilModificarFechaHora, true);
            logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Coil Modificar ({Direccion})=true OK en {Dispositivo}",
                DateTime.Now, SiteRegisterMap.CoilModificarFechaHora, dispositivo.Nombre);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo activar el Coil 'Modificar' Fecha/Hora ({Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.CoilModificarFechaHora, dispositivo.Nombre);
        }

        try
        {
            await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroModoEdicionFechaHora, 0);
            logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Registro ModoEdicion ({Direccion})=0 OK en {Dispositivo}",
                DateTime.Now, SiteRegisterMap.RegistroModoEdicionFechaHora, dispositivo.Nombre);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo entrar en modo edición de Fecha/Hora (registro {Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.RegistroModoEdicionFechaHora, dispositivo.Nombre);
        }

        // "Escoger" (registro 715, ver comentario grande en SiteRegisterMap):
        // la macro fecha_hora.c de la UTD copia el reloj real HACIA 699-706
        // cuando Escoger=1 (nos pisa lo que escribamos -- el revert de
        // siempre) y AL REVÉS, 699-706 hacia el reloj real, cuando Escoger=0.
        // Ponerlo en 0 acá, para toda la sesión de edición, para que cuando
        // GuardarFechaHoraAsync escriba los campos la macro los empuje de
        // verdad hacia el reloj real en vez de perderlos en el próximo
        // ciclo. Inofensivo dejarlo así mientras el usuario edita: lo único
        // que pasa con Escoger=0 y sin haber escrito campos todavía es que
        // la macro reempuja el último valor real que ya había (sin cambio
        // efectivo) en vez de refrescar 699-706 en vivo -- no importa
        // porque durante la edición esos campos ya los maneja el usuario.
        try
        {
            await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroEscogerFechaHora, 0);
            logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Registro Escoger ({Direccion})=0 OK en {Dispositivo}",
                DateTime.Now, SiteRegisterMap.RegistroEscogerFechaHora, dispositivo.Nombre);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo poner 'Escoger' en modo escritura (registro {Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.RegistroEscogerFechaHora, dispositivo.Nombre);
        }
    }

    // EN USO (v3) -- llamado desde RealModbusWriter.GuardarFechaHoraAsync
    // (botón "Guardar"/"OK" de la app), después de escribir los campos.
    // Simétrico al de arriba: Coil 11 a false ("OK", vuelve a mostrar
    // "Modificar") y registro 716 de vuelta a 1.
    public static async Task SalirModoEdicionFechaHoraAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        try
        {
            await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.CoilModificarFechaHora, false);
            logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Coil Modificar ({Direccion})=false OK en {Dispositivo}",
                DateTime.Now, SiteRegisterMap.CoilModificarFechaHora, dispositivo.Nombre);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo desactivar el Coil 'Modificar' Fecha/Hora ({Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.CoilModificarFechaHora, dispositivo.Nombre);
        }

        try
        {
            await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroModoEdicionFechaHora, 1);
            logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Registro ModoEdicion ({Direccion})=1 OK en {Dispositivo}",
                DateTime.Now, SiteRegisterMap.RegistroModoEdicionFechaHora, dispositivo.Nombre);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo salir del modo edición de Fecha/Hora (registro {Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.RegistroModoEdicionFechaHora, dispositivo.Nombre);
        }

        // Vuelve a dejar "Escoger" en 1 (modo normal: la macro de la UTD
        // vuelve a copiar el reloj real HACIA 699-706) -- ver comentario
        // grande en EntrarModoEdicionFechaHoraAsync. IMPORTANTE: esto tiene
        // que llamarse DESPUÉS de darle tiempo a la macro de correr al
        // menos un ciclo con Escoger=0 luego de escribir los campos (ver
        // RealModbusWriter.GuardarFechaHoraAsync) -- si se llama enseguida,
        // nunca llega a empujar nuestro valor hacia el reloj real antes de
        // volver al modo "mostrar reloj en vivo".
        try
        {
            await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroEscogerFechaHora, 1);
            logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Registro Escoger ({Direccion})=1 OK en {Dispositivo}",
                DateTime.Now, SiteRegisterMap.RegistroEscogerFechaHora, dispositivo.Nombre);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo devolver 'Escoger' a modo lectura (registro {Direccion}) del dispositivo {Nombre}",
                SiteRegisterMap.RegistroEscogerFechaHora, dispositivo.Nombre);
        }
    }

    // Dispara un envío de FTP real y ahora -- distinto de guardar la
    // configuración de FTP (EscribirCamposAsync de arriba, IP/usuario/
    // contraseña/carpeta/horario). Ver DispararEnvioAsync (compartido con
    // SMS) y SiteRegisterMap.CoilEnvioFtp/RegistroFtpTipoMensaje.
    public static Task<bool> DispararEnvioFtpAsync(IModbusMaster master, Dispositivo dispositivo, ushort tipoMensaje, ILogger logger) =>
        DispararEnvioAsync(master, dispositivo, SiteRegisterMap.RegistroFtpTipoMensaje, SiteRegisterMap.CoilEnvioFtp, tipoMensaje, "FTP", logger);

    // Simétrico a DispararEnvioFtpAsync -- ver SiteRegisterMap.CoilEnvioSms/RegistroSmsTipoMensaje.
    public static Task<bool> DispararEnvioSmsAsync(IModbusMaster master, Dispositivo dispositivo, ushort tipoMensaje, ILogger logger) =>
        DispararEnvioAsync(master, dispositivo, SiteRegisterMap.RegistroSmsTipoMensaje, SiteRegisterMap.CoilEnvioSms, tipoMensaje, "SMS", logger);

    // Compartido entre FTP y SMS: toma el control de escritura igual que
    // cualquier otro guardado (mismo candado, sección "Consideraciones de
    // seguridad" del manual), escribe el tipo de mensaje (1 = UV, 3 =
    // Prueba -- confirmado con el proyecto Kinco real para FTP, ver
    // RegistroFtpTipoMensaje) y recién ahí pulsa el Coil de envío (1,
    // pausa corta, 0 de vuelta) -- ver el comentario junto a cada Coil* en
    // SiteRegisterMap sobre por qué es un pulso y no un estado fijo. El
    // orden importa: si el equipo lee el tipo de mensaje al ver subir el
    // Coil, escribirlo después no serviría de nada. Sin relectura de
    // confirmación de ninguno de los dos (a diferencia de los campos de
    // texto/número): ni un Coil que vuelve a 0 solo ni un "tipo de
    // mensaje" efímero tienen un valor "esperado" contra el cual comparar
    // como si fueran datos guardados -- el éxito acá es que ninguna de las
    // escrituras haya tirado excepción, nada más.
    private static async Task<bool> DispararEnvioAsync(
        IModbusMaster master, Dispositivo dispositivo, int registroTipoMensaje, int coilEnvio, ushort tipoMensaje, string etiqueta, ILogger logger)
    {
        if (!await TomarControlEscrituraAsync(master, dispositivo, logger))
        {
            return false;
        }

        try
        {
            await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)registroTipoMensaje, tipoMensaje);
            await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)coilEnvio, true);
            await Task.Delay(EsperaCorta);
            await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)coilEnvio, false);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo disparar el envío de {Etiqueta} (Coil {Direccion}) del dispositivo {Nombre}",
                etiqueta, coilEnvio, dispositivo.Nombre);
            return false;
        }
        finally
        {
            await DevolverControlEscrituraAsync(master, dispositivo, logger);
        }
    }

    // Devuelve true si se pudo leer y validar al menos un campo -- lo usa
    // ModbusPollingService para decidir si esta lectura cuenta como
    // "config de sitio fresca" (ConfiguracionSitioLeidaEn) o si el ciclo
    // entero fue puro ruido y no hay que confiar en nada de lo que quedó
    // en el objeto Dispositivo.
    public static async Task<bool> LeerCamposAsync(IModbusMaster master, Dispositivo dispositivo, ILogger logger)
    {
        bool huboExito = false;

        foreach (var campo in SiteRegisterMap.Campos)
        {
            if (campo.ExcluirDeSondeoPasivo)
            {
                continue;
            }

            try
            {
                await LeerCampoAsync(master, dispositivo, campo);
                huboExito = true;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "No se pudo leer '{Campo}' (dirección {Direccion}) del dispositivo {Nombre}",
                    campo.Propiedad, campo.Direccion, dispositivo.Nombre);
            }
        }

        return huboExito;
    }

    // Escribe y relee para confirmar -- un ACK a nivel protocolo no
    // garantiza que el valor haya quedado grabado del otro lado. Si lo
    // releído no coincide, tira (el llamador lo cuenta como fallo de este
    // campo). Mismo patrón que documenta la especificación para Fecha/Hora.
    // La comparación en sí está en ConfirmarCampoAsync, compartida con la
    // reconfirmación demorada de EscribirCamposAsync.
    private static async Task EscribirCampoAsync(IModbusMaster master, Dispositivo dispositivo, CampoSitio campo)
    {
        var propiedad = typeof(Dispositivo).GetProperty(campo.Propiedad)!;
        var valorActual = propiedad.GetValue(dispositivo);
        if (valorActual is null)
        {
            return; // nada configurado todavía para este campo -- no hay qué escribir
        }

        if (campo.Tipo == TipoRegistroSitio.String)
        {
            // Sin tope de largo fijo (a pedido, campos de FTP): el texto
            // real varía caso a caso, corto o largo, y no hay forma de
            // saberlo de antemano. En cambio, LA ESCRITURA ES DINÁMICA --
            // solo se tocan los registros que hacen falta para ESTE valor
            // (su largo + 1 registro en 0 que lo termina), nunca los
            // LongitudRegistros completos de punta a punta como antes. Así:
            //   - un valor corto nunca pisa el campo vecino (antes sí: se
            //     escribían ceros de relleno hasta el techo entero aunque
            //     el texto real fuera corto, y ese relleno podía llegar a
            //     invadir el siguiente campo si el techo estaba mal puesto);
            //   - un valor largo solo avanza tanto como realmente necesita,
            //     hasta el techo de seguridad (`campo.LongitudRegistros`,
            //     elegido en SiteRegisterMap para no llegar a pisar el
            //     siguiente campo CONOCIDO -- ver comentario ahí sobre el
            //     margen real entre cada dirección).
            // `dispositivo` (y lo que se persiste después en la base) se
            // actualiza si hizo falta truncar al techo, para que quede
            // reflejando lo mismo que de verdad entró en el equipo --
            // ConfirmarCampoAsync compara contra esto mismo.
            var texto = (string)valorActual;
            if (texto.Length > campo.LongitudRegistros)
            {
                texto = texto[..campo.LongitudRegistros];
                propiedad.SetValue(dispositivo, texto);
            }

            int cantidadAEscribir = Math.Min(texto.Length + 1, campo.LongitudRegistros);
            var registros = ModbusStringCodec.PackAscii(texto, cantidadAEscribir);
            await master.WriteMultipleRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, registros);
        }
        else if (campo.Tipo == TipoRegistroSitio.UInt32)
        {
            uint valorEsperado = propiedad.PropertyType == typeof(string)
                ? uint.Parse((string)valorActual)
                : Convert.ToUInt32(valorActual);
            var (bajo, alto) = DescomponerUInt32(valorEsperado);
            await master.WriteMultipleRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, new[] { bajo, alto });
        }
        else
        {
            ushort valorEsperado = propiedad.PropertyType == typeof(string)
                ? ushort.Parse((string)valorActual)
                : Convert.ToUInt16(valorActual);
            await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)campo.Direccion, valorEsperado);
        }

        await ConfirmarCampoAsync(master, dispositivo, campo);
    }

    // Relee el campo y compara contra el valor ya cargado en `dispositivo`
    // (el que EscribirCampoAsync acaba de intentar escribir) -- separado
    // para poder llamarlo dos veces: una vez al toque de escribir (adentro
    // de EscribirCampoAsync) y otra vez pasado un rato (reconfirmación
    // demorada en EscribirCamposAsync), sin duplicar la lógica.
    private static async Task ConfirmarCampoAsync(IModbusMaster master, Dispositivo dispositivo, CampoSitio campo)
    {
        var propiedad = typeof(Dispositivo).GetProperty(campo.Propiedad)!;
        var valorActual = propiedad.GetValue(dispositivo)!;

        if (campo.Tipo == TipoRegistroSitio.String)
        {
            var valorEsperado = (string)valorActual;
            var registrosLeidos = await master.ReadHoldingRegistersAsync(
                dispositivo.SlaveId, (ushort)campo.Direccion, (ushort)campo.LongitudRegistros);
            var valorConfirmado = ModbusStringCodec.UnpackAscii(registrosLeidos);

            if (valorConfirmado != valorEsperado)
            {
                throw new InvalidOperationException(
                    $"No se confirmó la escritura: se mandó '{valorEsperado}' pero el equipo tiene '{valorConfirmado}'.");
            }
        }
        else if (campo.Tipo == TipoRegistroSitio.UInt32)
        {
            uint valorEsperado = propiedad.PropertyType == typeof(string)
                ? uint.Parse((string)valorActual)
                : Convert.ToUInt32(valorActual);
            var registrosLeidos = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, (ushort)campo.LongitudRegistros);
            var valorConfirmado = CombinarUInt32(registrosLeidos[0], registrosLeidos[1]);

            if (valorConfirmado != valorEsperado)
            {
                throw new InvalidOperationException(
                    $"No se confirmó la escritura: se mandó {valorEsperado} pero el equipo tiene {valorConfirmado}.");
            }
        }
        else
        {
            ushort valorEsperado = propiedad.PropertyType == typeof(string)
                ? ushort.Parse((string)valorActual)
                : Convert.ToUInt16(valorActual);
            var registrosLeidos = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, 1);

            if (registrosLeidos[0] != valorEsperado)
            {
                throw new InvalidOperationException(
                    $"No se confirmó la escritura: se mandó {valorEsperado} pero el equipo tiene {registrosLeidos[0]}.");
            }
        }
    }

    // Contraseña UTD (dirección 249): escribir el valor nuevo directo (un
    // solo write) nunca persistía (confirmado con hardware real -- ACK
    // válido, pero relee 0 al toque). Hipótesis confirmada con hardware
    // real, calcada del flujo del Interrogador portátil (que sí logra
    // cambiarla): para entrar a "Unidad de Verificación" hace falta
    // escribir/confirmar la contraseña VIGENTE primero -- la UTD exige ese
    // mismo "reafirmar lo actual" antes de aceptar un valor distinto, no
    // acepta cualquier valor nuevo de una. Con esta secuencia (reafirmar +
    // nuevo) persiste ~9 de cada 10 veces -- la falla ocasional que queda
    // la atrapa la reconfirmación de EscribirCamposAsync, igual que
    // cualquier otro campo. Por eso acá, a diferencia de
    // EscribirCampoAsync (un solo write), se lee el valor real actual, se
    // reescribe tal cual (paso 1, "reafirmar"), y recién después se
    // escribe el valor nuevo (paso 2).
    private static async Task EscribirContrasenaUtdAsync(IModbusMaster master, Dispositivo dispositivo, CampoSitio campo, ILogger logger)
    {
        var propiedad = typeof(Dispositivo).GetProperty(campo.Propiedad)!;
        var valorActual = propiedad.GetValue(dispositivo);
        if (valorActual is null)
        {
            return; // nada configurado todavía -- no hay qué escribir
        }

        var valorNuevo = uint.Parse((string)valorActual);
        var (bajoNuevo, altoNuevo) = DescomponerUInt32(valorNuevo);

        // Logs detallados a propósito (no solo el genérico de arriba) --
        // esto sigue en investigación (ver comentario grande abajo), así
        // que cada paso queda visible con su hora exacta en el log para
        // poder reconstruir la secuencia completa después.
        var enElEquipo = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, (ushort)campo.LongitudRegistros);
        var actualEnElEquipo = CombinarUInt32(enElEquipo[0], enElEquipo[1]);
        logger.LogInformation(
            "ContrasenaUtd[{Dispositivo}]: leído actual={Actual}, se va a reafirmar y escribir nuevo={Nuevo}.",
            dispositivo.Nombre, actualEnElEquipo, valorNuevo);

        // Paso 1: reafirmar la contraseña vigente (si ya coincide con la
        // nueva, este paso no cambia nada, pero repetirlo no hace daño).
        // Se escriben las dos palabras juntas (mismo registro Modbus,
        // ambos words) para no dejar una combinación mitad vieja/mitad
        // nueva entre medio.
        await master.WriteMultipleRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, new[] { enElEquipo[0], enElEquipo[1] });
        logger.LogInformation("ContrasenaUtd[{Dispositivo}]: paso 1 (reafirmar {Actual}) enviado.",
            dispositivo.Nombre, actualEnElEquipo);

        // Paso 2: recién ahora el valor nuevo.
        await master.WriteMultipleRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, new[] { bajoNuevo, altoNuevo });
        logger.LogInformation("ContrasenaUtd[{Dispositivo}]: paso 2 (nuevo {Nuevo}) enviado.",
            dispositivo.Nombre, valorNuevo);

        var registrosLeidos = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, (ushort)campo.LongitudRegistros);
        var leido = CombinarUInt32(registrosLeidos[0], registrosLeidos[1]);
        logger.LogInformation("ContrasenaUtd[{Dispositivo}]: relectura inmediata={Leido} (esperado {Nuevo}).",
            dispositivo.Nombre, leido, valorNuevo);

        if (leido != valorNuevo)
        {
            throw new InvalidOperationException(
                $"No se confirmó la escritura: se mandó {valorNuevo} pero el equipo tiene {leido}.");
        }
    }

    private static async Task LeerCampoAsync(IModbusMaster master, Dispositivo dispositivo, CampoSitio campo)
    {
        var propiedad = typeof(Dispositivo).GetProperty(campo.Propiedad)!;

        // Descarta una lectura inválida: deja el campo en null (no en el
        // valor viejo) y recién ahí tira. A pedido explícito -- el front
        // nunca debe mostrar como "actual" algo que no se pudo confirmar en
        // este ciclo, ni siquiera el último valor bueno conocido. `null` (no
        // "") es clave para que siga siendo seguro: EscribirCampoAsync
        // salta los campos null al guardar, así que esto no reintroduce el
        // bug de borrado real que motivó el chequeo de vacío (ver más abajo).
        void Descartar(string motivo)
        {
            propiedad.SetValue(dispositivo, null);
            throw new InvalidOperationException(motivo);
        }

        if (campo.Tipo == TipoRegistroSitio.String)
        {
            var registros = await master.ReadHoldingRegistersAsync(
                dispositivo.SlaveId, (ushort)campo.Direccion, (ushort)campo.LongitudRegistros);
            var valor = ModbusStringCodec.UnpackAscii(registros);

            // Un bus RS-485 al límite puede devolver un CRC válido con un
            // registro individual corrupto (ver caso real: registro que
            // debía ser '.' llegó como 2136 en vez de 46) -- UnpackAscii no
            // tiene forma de detectarlo solo, así que se valida acá antes
            // de aceptar el valor.
            if (!ModbusStringCodec.EsAsciiImprimible(valor))
            {
                Descartar($"Lectura descartada: '{campo.Propiedad}' contiene caracteres no imprimibles (posible glitch de comunicación).");
            }

            // Un string vacío pasa el chequeo de arriba por vacuidad (no hay
            // ningún carácter que lo reviente) -- pero un campo entero de 17
            // registros leyendo 0x0000 en todos es exactamente la firma que
            // ya vimos cuando la conexión estaba rota de verdad (ver
            // CONTEXTONuevo.md/PENDIENTES: direcciones reales devolviendo
            // puro cero con Err=0), no un dato real del equipo.
            if (valor.Length == 0)
            {
                Descartar($"Lectura descartada: '{campo.Propiedad}' vino completamente vacía (probable desconexión, no un valor real).");
            }

            // Chequeo de formato adicional cuando existe (ver comentario en
            // SiteRegisterMap): un registro corrupto enmascarado a 1 byte
            // puede seguir siendo "imprimible" (ej. un contador interno que
            // decodifica como ':', ';', etc.) sin dejar de ser basura.
            if (campo.ValidadorAdicional is not null && !campo.ValidadorAdicional(valor))
            {
                Descartar($"Lectura descartada: '{campo.Propiedad}' = '{valor}' no tiene el formato esperado.");
            }

            propiedad.SetValue(dispositivo, valor);
        }
        else if (campo.Tipo == TipoRegistroSitio.UInt32)
        {
            var registros = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, (ushort)campo.LongitudRegistros);
            var combinado = CombinarUInt32(registros[0], registros[1]);
            object valor = propiedad.PropertyType == typeof(string)
                ? combinado.ToString()
                : (long)combinado;
            propiedad.SetValue(dispositivo, valor);
        }
        else
        {
            var registros = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)campo.Direccion, 1);
            object valor = propiedad.PropertyType == typeof(string)
                ? registros[0].ToString()
                : (int)registros[0];
            propiedad.SetValue(dispositivo, valor);
        }
    }
}

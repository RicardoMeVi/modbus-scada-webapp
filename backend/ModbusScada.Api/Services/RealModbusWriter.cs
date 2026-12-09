using System.Net.Sockets;
using ModbusScada.Api.Models;
using ModbusScada.Api.Services.Modbus;
using NModbus;
using System.Linq;

namespace ModbusScada.Api.Services;

public class RealModbusWriter : IModbusWriter
{
    // El PLC de la UTD revierte un cambio de Fecha/Hora en ~1-2s (pisa
    // esos registros con su reloj real, ver EscribirConControlAsync). Se
    // relee después de esta espera para saber si el valor se sostuvo y no
    // responder "guardado OK" cuando en realidad no quedó nada.
    private static readonly TimeSpan EsperaConfirmacion = TimeSpan.FromMilliseconds(1500);

    // Cuánto esperar, con "Escoger" (registro 715) ya en 0, antes de
    // devolverlo a 1 -- tiempo de sobra para que la macro fecha_hora.c de
    // la UTD corra al menos un ciclo completo y empuje 699-706 hacia el
    // reloj real (LW10000-10005). El Timer List del proyecto Kinco de la
    // UTD (visto en DTools, ventana "Fecha Hora ICH") confirma que
    // fecha_hora.c corre en un timer libre de 1000ms ("All time", nunca se
    // detiene, no está sincronizado con nuestra escritura). Con una espera
    // también de 1000ms había riesgo real de alineación de fases: si el
    // timer de la UTD dispara justo antes de que pongamos Escoger=0, el
    // siguiente tick no llega hasta casi 1000ms después, justo cuando nuestra
    // espera ya se estaba por cumplir -- sin garantía de agarrar ni un ciclo
    // completo. Se sube a 2000ms (el doble del período conocido) para
    // garantizar al menos un ciclo sin importar la fase. Sospecha de que esto
    // explica por qué Año nunca se sostenía en el reloj real mientras
    // Día/Mes/Hora/Minutos/Segundos sí: estos últimos probablemente tienen
    // binding directo a registros de sistema del reloj (ver el misterio del
    // offset de Minutos/Segundos en CONTEXTONuevo.md 3.1), por lo que no
    // dependen de que este relevo alcance a correr -- Año sí depende de él
    // por completo.
    private static readonly TimeSpan EsperaComitEscoger = TimeSpan.FromMilliseconds(2000);

    // Margen para el chequeo de "Segundos" en GuardarFechaHoraAsync: cuánto
    // puede haber avanzado el reloj real entre que escribimos y releemos
    // (EsperaComitEscoger + EsperaConfirmacion ya suman ~3.5s) sin que se
    // considere que "no se sostuvo". Con margen de sobra para el tiempo de
    // las escrituras/relecturas Modbus en sí.
    private const int ToleranciaSegundos = 8;

    private readonly ModbusFactory _modbusFactory = new();
    private readonly IModbusConnectionFactory _connectionFactory;
    private readonly ILogger<RealModbusWriter> _logger;

    public RealModbusWriter(IModbusConnectionFactory connectionFactory, ILogger<RealModbusWriter> logger)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    // Sesión de escritura sostenida -- ver IModbusWriter.IniciarSesionEscrituraAsync
    // y el comentario grande en SiteConfigModbusIO.
    public async Task<bool> IniciarSesionEscrituraAsync(Dispositivo dispositivo, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo,
            master => SiteConfigModbusIO.IniciarSesionEscrituraAsync(master, dispositivo, _logger), ct);
    }

    public async Task TerminarSesionEscrituraAsync(Dispositivo dispositivo, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        await EjecutarConMasterAsync(dispositivo, async master =>
        {
            await SiteConfigModbusIO.TerminarSesionEscrituraAsync(master, dispositivo, _logger);
            return true;
        }, ct);
    }

    public async Task<bool> EscribirAsync(Dispositivo dispositivo, RegistroModbus registro, double valor, CancellationToken ct = default)
    {
        // Ver comentario en IModbusConnectionFactory.BloquearAsync: sin
        // esto, esta escritura (que llega por HTTP, en cualquier momento)
        // podía entrelazarse en el cable con el sondeo de fondo que
        // corre cada 5s.
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo,
            master => EscribirConControlAsync(master, dispositivo, registro, valor), ct);
    }

    // Pantalla "Bitácora"/"Estado USB" -- ver el comentario grande junto a
    // SiteRegisterMap.CoilEstadoUsbUtd sobre cómo se confirmaron estas tres
    // direcciones contra hardware real. Solo lectura, sin candado -- no hay
    // nada que escribir.
    public async Task<bool> LeerEstadoUsbUtdAsync(Dispositivo dispositivo, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo, async master =>
        {
            var leido = await master.ReadCoilsAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.CoilEstadoUsbUtd, 1);
            return leido[0];
        }, ct);
    }

    // Dispara el guardado de bitácora en la UTD -- pulso del Coil 1000
    // (prender, pausa corta, apagar), mismo patrón que el envío de FTP/SMS
    // (ver SiteConfigModbusIO.DispararEnvioAsync), pero sin ningún registro
    // de "tipo" que escribir antes -- acá el pulso solo ya alcanza.
    public async Task<bool> GuardarBitacoraUtdAsync(Dispositivo dispositivo, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo,
            master => PulsarCoilAsync(master, dispositivo, SiteRegisterMap.CoilGuardarBitacoraUtd), ct);
    }

    // Expulsa la USB del puerto de la UTD -- mismo patrón de pulso que
    // GuardarBitacoraUtdAsync, Coil 121.
    public async Task<bool> ExpulsarUsbUtdAsync(Dispositivo dispositivo, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo,
            master => PulsarCoilAsync(master, dispositivo, SiteRegisterMap.CoilExpulsarUsbUtd), ct);
    }

    // Compartido entre GuardarBitacoraUtdAsync/ExpulsarUsbUtdAsync: toma el
    // candado de escritura, pulsa el coil (prender, pausa corta, apagar) y
    // lo devuelve -- mismo patrón que SiteConfigModbusIO.DispararEnvioAsync,
    // sin el registro de "tipo de mensaje" que ese sí necesita.
    private async Task<bool> PulsarCoilAsync(IModbusMaster master, Dispositivo dispositivo, int coil)
    {
        if (!await SiteConfigModbusIO.TomarControlEscrituraAsync(master, dispositivo, _logger))
        {
            return false;
        }

        try
        {
            await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)coil, true);
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)coil, false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo pulsar el Coil {Coil} del dispositivo {Nombre}", coil, dispositivo.Nombre);
            return false;
        }
        finally
        {
            await SiteConfigModbusIO.DevolverControlEscrituraAsync(master, dispositivo, _logger);
        }
    }

    // Toma el registro de control (26) antes de escribir y lo devuelve
    // después -- igual que SiteConfigModbusIO.EscribirCamposAsync para Datos
    // del sitio/SMS/FTP (confirmado con hardware real que sin ese candado la
    // UTD revierte la escritura poco después, ver CONTEXTONuevo.md sección
    // 4). El control genérico de registros (RegistroControl.jsx, ej. el
    // switch de Bomba) pasa por acá. Fecha/Hora YA NO pasa por acá -- ver
    // EntrarModoEdicionFechaHoraAsync/GuardarFechaHoraAsync abajo (flujo
    // de dos pasos).
    private async Task<bool> EscribirConControlAsync(IModbusMaster master, Dispositivo dispositivo, RegistroModbus registro, double valor)
    {
        if (!await SiteConfigModbusIO.TomarControlEscrituraAsync(master, dispositivo, _logger))
        {
            throw new InvalidOperationException(
                $"No se pudo tomar el control de escritura del dispositivo '{dispositivo.Nombre}'.");
        }

        try
        {
            await EscribirEnMasterAsync(master, dispositivo, registro, valor);
            return true;
        }
        finally
        {
            await SiteConfigModbusIO.DevolverControlEscrituraAsync(master, dispositivo, _logger);
        }
    }

    // v3 EN PRUEBA -- primer paso del flujo de dos pasos para Fecha/Hora.
    // Toma el candado de escritura (registro 26) y AHORA TAMBIÉN activa el
    // modo edición completo (Coil 11 a 1 + Registro 716 a 0, ver
    // SiteConfigModbusIO.EntrarModoEdicionFechaHoraAsync), sostenido -- no
    // se apaga hasta que se llame a GuardarFechaHoraAsync.
    //
    // Por qué el cambio (v2 -> v3): el usuario reportó que en el equipo
    // FÍSICO real, al apretar "Modificar" el botón cambia a "OK" y se
    // QUEDA así (sostenido) hasta que se aprieta "OK" -- recién ahí vuelve
    // a "Modificar". v2 (más abajo en el historial) no tocaba el Coil acá
    // -- solo lo pulsaba pegado a la escritura en Guardar -- así que el
    // panel físico nunca mostraba "OK" al apretar Modificar desde la app,
    // contradiciendo el comportamiento real. La hipótesis del "flanco"
    // (v2: hace falta un 0→1 fresco pegado a la escritura, sostenerlo
    // antes no sirve) se había probado ÚNICAMENTE escribiendo el Coil 11
    // solo, sin el Registro 716 -- que según la macro Kinco
    // (`modhrfecha.c`) es el que de verdad decide qué texto mostrar y si
    // los campos están desbloqueados (ver comentario grande en
    // `SiteRegisterMap.RegistroModoEdicionFechaHora`). v3 prueba escribir
    // los dos juntos y sostenidos, replicando exactamente lo que hace el
    // switch físico "Modificar"/"Guardar". El `using` de acá abajo suelta
    // nada más el candado LOCAL del puerto serial (para que el sondeo de
    // fondo pueda seguir leyendo mientras el usuario edita en el
    // navegador) -- el registro 26 (y ahora también Coil 11/716) quedan
    // así en el EQUIPO hasta que GuardarFechaHoraAsync los devuelva. Si el
    // usuario nunca llega a guardar, queda así hasta el próximo Modificar/
    // guardado puntual -- mismo trade-off ya documentado para el candado
    // por pantalla que se probó antes.
    public async Task<bool> EntrarModoEdicionFechaHoraAsync(Dispositivo dispositivo, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo, async master =>
        {
            var tomoControl = await SiteConfigModbusIO.TomarControlEscrituraAsync(master, dispositivo, _logger);
            if (!tomoControl)
            {
                return false;
            }

            await SiteConfigModbusIO.EntrarModoEdicionFechaHoraAsync(master, dispositivo, _logger);
            return true;
        }, ct);
    }

    // v3 EN PRUEBA -- segundo paso. Escribe TODOS los campos editados de
    // una sesión (sin volver a tomar el candado 26, ya está tomado, ni
    // pulsar el Coil 11, ya está sostenido en 1 desde
    // EntrarModoEdicionFechaHoraAsync). Al final, sale del modo edición
    // (Coil 11 a 0 + registro 716 a 1 -- SalirModoEdicionFechaHoraAsync,
    // replica el "OK" físico) y suelta el candado. Devuelve los nombres de
    // los campos que NO se sostuvieron tras la relectura (vacío = todos
    // bien; en pruebas anteriores contra la UTD real nunca estuvo vacío --
    // el PLC revierte el valor en 1-2s, problema YA CONOCIDO y comunicado
    // al equipo de UTD: pisa 699-704 con su reloj real cada ciclo de
    // escaneo -- no hay más que ajustar de este lado hasta que ahí saquen
    // esa condición).
    public async Task<IReadOnlyList<string>> GuardarFechaHoraAsync(
        Dispositivo dispositivo, IReadOnlyList<(RegistroModbus Registro, double Valor)> cambios, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo, async master =>
        {
            try
            {
                // EXPERIMENTAL, a pedido: antes escribía cada campo por
                // separado (seis WriteSingleRegisterAsync sueltos, uno por
                // Día/Mes/Año/Hora/Minutos/Segundos). Se sospecha que eso
                // dejaba huecos de tiempo entre escrituras donde el ciclo de
                // escaneo del PLC alcanzaba a pisar algún campo ya escrito
                // antes de que llegaran los demás -- ver
                // EscribirCamposContiguosAsync más abajo, que junta en un
                // solo frame Write Multiple Registers los campos que caigan
                // en direcciones consecutivas. Nota 2026-12-09, corrige lo
                // que decía acá antes: con las direcciones actuales (ver
                // FechaHoraRegistros.Mapa) NO es una sola transacción --
                // 699-702 (Día/Mes/Año/Hora) van juntos en un
                // WriteMultipleRegisters, pero 704 (Minutos) y 706
                // (Segundos) quedan sueltos por el hueco en 703/705, son 3
                // transacciones Modbus reales con su propio ida-y-vuelta por
                // el puerto serie cada una. Ver logging [Diag FechaHora]
                // agregado hoy para medir esto en campo. Probado contra
                // hardware real (2026-09-23) sin que esto solo alcance para
                // que el cambio persista -- ver el comentario de
                // EntrarModoEdicionFechaHoraAsync/SiteConfigModbusIO sobre
                // el PLC revirtiendo el valor.
                _logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Entrando a GuardarFechaHoraAsync, {N} campos en {Dispositivo}",
                    DateTime.Now, cambios.Count, dispositivo.Nombre);

                await EscribirCamposContiguosAsync(master, dispositivo, cambios, _logger);

                _logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} EscribirCamposContiguosAsync terminó, arrancando espera de {Ms}ms",
                    DateTime.Now, EsperaComitEscoger.TotalMilliseconds);

                // Le da tiempo a la macro fecha_hora.c de la UTD de correr
                // al menos un ciclo con Escoger=0 (puesto en
                // EntrarModoEdicionFechaHoraAsync) y empujar lo que
                // acabamos de escribir en 699-706 hacia el reloj real
                // (LW10000-10005) -- ver el comentario grande en
                // SiteRegisterMap.RegistroEscogerFechaHora. Sin esta espera,
                // SalirModoEdicionFechaHoraAsync (que devuelve Escoger a 1,
                // "modo lectura") podría correr antes de que la macro
                // llegue a hacer el empuje, perdiendo el cambio igual que
                // antes de encontrar esta variable.
                await Task.Delay(EsperaComitEscoger);

                _logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Espera de {Ms}ms terminada, llamando SalirModoEdicionFechaHoraAsync",
                    DateTime.Now, EsperaComitEscoger.TotalMilliseconds);

                await SiteConfigModbusIO.SalirModoEdicionFechaHoraAsync(master, dispositivo, _logger);

                // Misma espera/relectura que el flujo viejo por campo --
                // ver comentario grande de EsperaConfirmacion más arriba.
                await Task.Delay(EsperaConfirmacion);

                _logger.LogInformation("[Diag FechaHora] {Ts:HH:mm:ss.fff} Espera de confirmación de {Ms}ms terminada, releyendo campos",
                    DateTime.Now, EsperaConfirmacion.TotalMilliseconds);

                var noSostenidos = new List<string>();
                foreach (var (registro, valor) in cambios)
                {
                    try
                    {
                        var releido = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)registro.Direccion, 1);

                        _logger.LogInformation(
                            "[Diag FechaHora] {Ts:HH:mm:ss.fff} Relectura '{Campo}' (dirección {Direccion}): escrito {Escrito}, ahora vale {Actual}",
                            DateTime.Now, registro.Nombre, registro.Direccion, valor, releido[0]);

                        // "Segundos" tiquetea en tiempo real aun cuando el
                        // guardado SÍ se sostuvo -- entre que escribimos y
                        // releemos pasan ~EsperaComitEscoger+EsperaConfirmacion
                        // de segundos reales (más lo que tarde el propio
                        // Modbus), así que exigir una coincidencia EXACTA acá
                        // marca como "no sostenido" guardados que en realidad
                        // funcionaron perfecto. Se acepta si el valor leído
                        // está una distancia razonable hacia ADELANTE del
                        // escrito (con wraparound en 60) -- el resto de los
                        // campos (Día/Mes/Año/Hora/Minutos) si cambiaron es
                        // porque de verdad no se sostuvo, así que esos siguen
                        // exigiendo coincidencia exacta.
                        bool sostenido;
                        if (registro.Nombre == "Segundos")
                        {
                            var diferencia = ((releido[0] - (int)valor) % 60 + 60) % 60;
                            sostenido = diferencia <= ToleranciaSegundos;
                        }
                        else
                        {
                            sostenido = releido[0] == (ushort)valor;
                        }

                        if (!sostenido)
                        {
                            _logger.LogWarning(
                                "'{Campo}' (dirección {Direccion}) de {Dispositivo}: no se sostuvo -- se escribió {Escrito}, {Espera}ms después vale {Actual}.",
                                registro.Nombre, registro.Direccion, dispositivo.Nombre, valor, EsperaConfirmacion.TotalMilliseconds, releido[0]);
                            noSostenidos.Add(registro.Nombre);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "No se pudo releer '{Campo}' (dirección {Direccion}) de {Dispositivo} para confirmar la escritura.",
                            registro.Nombre, registro.Direccion, dispositivo.Nombre);
                        noSostenidos.Add(registro.Nombre);
                    }
                }

                return (IReadOnlyList<string>)noSostenidos;
            }
            finally
            {
                await SiteConfigModbusIO.DevolverControlEscrituraAsync(master, dispositivo, _logger);
            }
        }, ct);
    }

    // Agrupa los campos a escribir en el menor número de transacciones
    // Modbus posible: los Holding Register en direcciones consecutivas se
    // mandan juntos con Write Multiple Registers (función 16) en un solo
    // frame, en vez de una escritura suelta por campo (función 06) con
    // ida y vuelta propia cada una. Coils (no debería haber en Fecha/Hora,
    // pero por las dudas) y direcciones no contiguas se siguen escribiendo
    // sueltos.
    private static async Task EscribirCamposContiguosAsync(
        IModbusMaster master, Dispositivo dispositivo, IReadOnlyList<(RegistroModbus Registro, double Valor)> cambios, ILogger logger)
    {
        foreach (var (registro, valor) in cambios.Where(c => c.Registro.Tabla != TipoTablaModbus.HoldingRegister))
        {
            await EscribirEnMasterAsync(master, dispositivo, registro, valor);
        }

        var ordenados = cambios
            .Where(c => c.Registro.Tabla == TipoTablaModbus.HoldingRegister)
            .OrderBy(c => c.Registro.Direccion)
            .ToList();

        var i = 0;
        while (i < ordenados.Count)
        {
            var j = i;
            while (j + 1 < ordenados.Count && ordenados[j + 1].Registro.Direccion == ordenados[j].Registro.Direccion + 1)
            {
                j++;
            }

            var bloque = ordenados.GetRange(i, j - i + 1);
            if (bloque.Count == 1)
            {
                await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)bloque[0].Registro.Direccion, (ushort)bloque[0].Valor);
                logger.LogInformation(
                    "[Diag FechaHora] {Ts:HH:mm:ss.fff} WriteSingleRegister dirección {Direccion} ('{Campo}') = {Valor}",
                    DateTime.Now, bloque[0].Registro.Direccion, bloque[0].Registro.Nombre, bloque[0].Valor);
            }
            else
            {
                var datos = bloque.Select(c => (ushort)c.Valor).ToArray();
                await master.WriteMultipleRegistersAsync(dispositivo.SlaveId, (ushort)bloque[0].Registro.Direccion, datos);
                logger.LogInformation(
                    "[Diag FechaHora] {Ts:HH:mm:ss.fff} WriteMultipleRegisters dirección {Direccion}, {Campos} = [{Valores}]",
                    DateTime.Now, bloque[0].Registro.Direccion, string.Join(",", bloque.Select(c => c.Registro.Nombre)), string.Join(",", datos));
            }

            i = j + 1;
        }
    }

    private static async Task EscribirEnMasterAsync(IModbusMaster master, Dispositivo dispositivo, RegistroModbus registro, double valor)
    {
        switch (registro.Tabla)
        {
            case TipoTablaModbus.Coil:
                await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)registro.Direccion, valor != 0);
                break;
            case TipoTablaModbus.HoldingRegister:
                await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)registro.Direccion, (ushort)valor);
                break;
            default:
                throw new InvalidOperationException($"La tabla {registro.Tabla} es de solo lectura.");
        }
    }

    // RTU reutiliza la conexión persistente (ver IModbusConnectionFactory);
    // TCP abre una descartable por llamada. Compartido entre las tres
    // operaciones de arriba para no duplicar el manejo RTU/TCP tres veces.
    private async Task<T> EjecutarConMasterAsync<T>(Dispositivo dispositivo, Func<IModbusMaster, Task<T>> accion, CancellationToken ct)
    {
        if (dispositivo.Conexion == TipoConexion.Rtu)
        {
            var master = _connectionFactory.ObtenerMasterRtu(dispositivo);
            try
            {
                return await accion(master);
            }
            catch
            {
                _connectionFactory.CerrarConexionRtu(dispositivo.PuertoSerial!);
                throw;
            }
        }

        using var tcpClient = new TcpClient();
        await tcpClient.ConnectAsync(dispositivo.IpAddress!, dispositivo.Puerto, ct);
        using IModbusMaster masterTcp = _modbusFactory.CreateMaster(tcpClient);
        return await accion(masterTcp);
    }
}

using System.Text.RegularExpressions;
using ModbusScada.Api.Models;

namespace ModbusScada.Api.Services.Modbus;

public enum TipoRegistroSitio { String, UInt16, UInt32 }

// (nombre de la propiedad en Dispositivo, dirección Modbus real, tipo,
// largo en registros si es String, validación adicional opcional).
// Direcciones tomadas de la especificación del Interrogador portátil
// (secciones 3.1-3.4), con el ajuste -1 confirmado con hardware real (ver
// comentario más abajo, arriba de `Campos`). Los campos sin dirección
// confirmada (SmsTipoMensaje, FtpTipoMensaje) quedan deliberadamente fuera
// de este mapa -- se siguen guardando solo en la base de datos local, no
// se inventa una dirección para ellos. ContrasenaUtd (dirección 250) no
// venía en el manual del Interrogador -- se consiguió por otro lado y se
// confirmó con la misma prueba de escritura+relectura que NSM (251, la
// primera dirección probada, no coincidía con lo escrito -- 250 sí).
    //
// `ValidadorAdicional`: SiteConfigModbusIO ya descarta cualquier lectura
// con caracteres no imprimibles, pero eso no alcanza para todos los casos.
// Se probó primero exigirle formato IPv4 estricto a FtpIpServidor porque se
// había confirmado con hardware real que el registro 442 (el último del
// rango que documentaba el manual para este campo, 430-442) es en realidad
// un contador interno que sube solo (313, 314, 315...), no relleno en
// 0x00 como asumía ModbusStringCodec -- enmascarado a 1 byte, esos valores
// caen en rango imprimible igual (':', ';', etc.). El problema: esa
// "basura" cae en CUALQUIER lectura de una IP más corta que el campo (la
// inmensa mayoría), así que exigir el formato completo terminaba
// descartando literalmente todas las lecturas para siempre -- el campo
// nunca se actualizaba en la app por más que se cambiara en la UTD física.
// La solución real fue dejar ese registro 442 fuera del rango que se
// escribe siempre de punta a punta: nunca fue parte del dato, es un
// contador que pertenece al firmware (ver el comentario junto a
// FtpIpServidor más abajo sobre cómo esto cambió con la escritura
// dinámica y qué sigue pendiente ahí).
// `ExcluirDeSondeoPasivo`: no se relee en el sondeo de fondo automático
// (SiteConfigModbusIO.LeerCamposAsync, cada ~30s) -- solo se lee/escribe
// cuando el usuario guarda explícitamente desde "Datos del sitio"
// (EscribirCamposAsync, que ya hace escritura + relectura de confirmación
// antes de persistir). Pensado para ContrasenaUtd: como también es el PIN
// del modal de acceso a la app, un glitch de comunicación puntual en el
// sondeo pasivo podía pisarlo con basura sin que el usuario tocara nada,
// dejándolo afuera de su propia app con el PIN "correcto" que él mismo
// puso. A diferencia de Fecha/Hora (donde un valor fuera de rango se
// puede detectar y descartar), un PIN puede ser cualquier número -- no
// hay forma de distinguir "esto es basura" de "esto es un PIN real", así
// que la única defensa real es no releerlo pasivamente en absoluto.
public record CampoSitio(
    string Propiedad,
    int Direccion,
    TipoRegistroSitio Tipo,
    int LongitudRegistros = 1,
    Func<string, bool>? ValidadorAdicional = null,
    bool ExcluirDeSondeoPasivo = false);

public static class SiteRegisterMap
{
    // Registro de control de escritura -- "Tipo de dato" -> "Escritura
    // Kinco a Interrogador" en el menú físico secreto de la UTD (0 = la
    // UTD tiene el control y escribe hacia el maestro, 1 = el maestro
    // toma el control y puede escribir hacia la UTD). Encontrado por
    // prueba directa (diff de un rango de holding registers antes/después
    // de mover el toggle físico), no por el manual -- ahí no tiene
    // dirección asignada, solo aparece como campo visual en la pantalla
    // "Tipo de dato" (Figura 5). El manual sí describe el comportamiento
    // esperado (sección "Escritura de datos hacia la UTD" / "Consideraciones
    // de seguridad"): el Interrogador prende este candado al entrar a la
    // pantalla con contraseña "Unidad de Verificación" y lo apaga al
    // salir, dejando el equipo en modo lectura el resto del tiempo --
    // EscribirCamposAsync replica ese mismo prender/apagar alrededor de
    // cada guardado, en vez de depender de que alguien lo deje fijo a mano.
    public const int RegistroControlEscritura = 26;

    // Encontrado en el proyecto Kinco original del Interrogador ("Kinco
    // UTD v0512 Interrogador/HMI0/macro/modhrfecha.c" +.al), confirmado
    // ahí mismo con el editor Kinco (no solo el archivo .al) -- la
    // pantalla Fecha/Hora tiene su propio mecanismo de modo edición,
    // separado del candado general de arriba. El botón "Modificar" de esa
    // pantalla es un switch (Coil 11, 0X011) que cambia de texto según su
    // propio estado -- NO son dos botones distintos, es el mismo: "Modificar"
    // cuando está en 0, "Guardar" cuando pasa a 1. La macro modhrfecha
    // (disparada por un ciclo periódico del Kinco, no por el toque en sí)
    // hace `if(Boton==0) Param=1; if(Boton==1) Param=0;` -- Boton es ese
    // mismo Coil 11, Param es este Holding Register 716 (modhrfecha.al). O
    // sea: al ENTRAR en modo edición (Coil 11 pasa a 1) este registro baja
    // a 0; al SALIR ("Guardar", Coil 11 vuelve a 0) sube a 1.
    //
    // EntrarModoEdicionFechaHoraAsync/SalirModoEdicionFechaHoraAsync
    // (SiteConfigModbusIO) escriben los DOS: el Coil 11 de abajo (para
    // replicar el toque físico real del switch "Modificar"/"Guardar", así
    // la propia pantalla de la UTD queda mostrando el estado correcto si
    // alguien la está mirando en persona) y este registro 716 directo
    // (para no depender del ciclo periódico de la macro, que no es
    // instantáneo -- si solo tocáramos el Coil, quedaría una ventana en la
    // que 716 todavía no bajó a 0 mientras ya se intenta escribir Fecha/
    // Hora). Los dos juntos, no uno solo.
    public const int RegistroModoEdicionFechaHora = 716;

    // El mismo Coil 11 (0X011) que describe el comentario de arriba --
    // "Boton" en la macro modhrfecha. Se escribe además del registro 716,
    // no en su lugar (ver ahí mismo por qué).
    public const int CoilModificarFechaHora = 11;

    // RegistroComandoEscritura (27, "WRITE" en macro escritura_lec.c/.al,
    // holding register al lado del 26) -- SIN USAR. Se probó como pulso de
    // "confirmar" alrededor del modo edición de Fecha/Hora y no cambió
    // nada: el revert de Fecha/Hora no es por falta de confirmación sino
    // porque el PLC pisa esos registros con su reloj real cada ciclo (ver
    // comentario en SiteConfigModbusIO.EntrarModoEdicionFechaHoraAsync). Se
    // deja documentado porque es un registro real del proyecto Kinco, por
    // si en algún momento aparece un uso concreto para él.
    public const int RegistroComandoEscritura = 27;

    // CONTEXTONuevo.md, sección 3.3: "EnvioFTP (sin implementar) | 27* | 28
    // | Bit | *sin confirmar". CONFIRMADO además con el proyecto Kinco real
    // (no solo el manual): la pantalla "32:FTP" tiene un componente Bit
    // ("BL6") configurado en PLC0:0X:28 -- con el mismo ajuste -1 que el
    // resto del mapa (cruzado también contra IP/Usuario/Contraseña/
    // Carpeta/Hora/Minuto de esta misma pantalla, todos coincidiendo con
    // lo ya codificado acá), la dirección real es 27. Sigue sin probarse
    // el COMPORTAMIENTO (si hace falta un pulso o alcanza con dejarlo en
    // 1) porque no se llegó a ver la macro que lo usa. Es un Coil (0X),
    // tabla de direcciones distinta de RegistroComandoEscritura de arriba
    // aunque casualmente comparten el número 27 -- no es el mismo
    // registro, no hay colisión real.
    // DispararEnvioFtpAsync (SiteConfigModbusIO) lo pulsa (1 y de vuelta a
    // 0) asumiendo que se comporta como un botón físico momentáneo. Si al
    // probar en campo no dispara el envío real, ver primero
    // RegistroFtpTipoMensaje más abajo -- sin ese valor puesto, el equipo
    // puede estar ignorando el pulso por no saber qué mandar.
    public const int CoilEnvioFtp = 27;

    // CONTEXTONuevo.md, sección 3.4: "EnvioSMS (sin implementar) | 25* | 26
    // | Bit | *sin confirmar" -- mismo caveat que CoilEnvioFtp de arriba,
    // pero sin la confirmación cruzada con el proyecto Kinco real todavía
    // (dirección por analogía con el patrón de FTP, -1 sobre el manual).
    // DispararEnvioSmsAsync (SiteConfigModbusIO) lo pulsa igual que el de
    // FTP.
    public const int CoilEnvioSms = 25;

    // CONFIRMADO con el proyecto Kinco real: la pantalla "32:FTP" tiene un
    // componente Number ("NI1", rango Min=1 Max=3, 16-bit unsigned)
    // configurado en PLC0:4X:25 -- el MISMO rango que usa esta app para
    // "Tipo de mensaje" (1 = UV, 3 = Prueba). Con el ajuste -1 de siempre,
    // la dirección real es 24. Esto es lo que CONTEXTONuevo.md documentaba
    // como "kID2 (sin implementar)" por analogía -- ya no es una analogía,
    // es la dirección real de FtpTipoMensaje.
    //
    // Deliberadamente FUERA de `Campos` de abajo (no se lee/reconfirma
    // como el resto de la configuración de FTP): a diferencia de IP/
    // Usuario/etc., esto no es algo que se "guarda" -- es un valor que se
    // manda junto con el pulso del Coil en el momento de enviar (ver
    // DispararEnvioFtpAsync), calcado del propio flujo físico (elegís el
    // tipo, apretás enviar). Probablemente explique por qué el pulso solo
    // al Coil no alcanzaba: el equipo nunca se enteraba de QUÉ tipo de
    // mensaje mandar.
    public const int RegistroFtpTipoMensaje = 24;

    // Análogo de RegistroFtpTipoMensaje para SMS ("kID (sin implementar)"
    // en CONTEXTONuevo.md sección 3.4, manual 24 -> real 23) -- mismo
    // patrón esperado por analogía con FTP, todavía sin una captura del
    // proyecto Kinco que lo confirme directo como con FTP.
    public const int RegistroSmsTipoMensaje = 23;

    // Nombres de RegistroModbus para Fecha/Hora -- deben coincidir con las
    // claves de ModbusPollingService.CamposReloj. Las direcciones reales
    // viven en FechaHoraRegistros.cs (confirmadas con hardware real), no
    // acá. Usado para decidir cuándo aplicar el modo edición de arriba en
    // RealModbusWriter.
    public static readonly IReadOnlySet<string> CamposFechaHora =
        new HashSet<string> { "Día", "Mes", "Año", "Hora", "Minutos", "Segundos" };

    // Mismo formato que valida el frontend (FichaSitio.jsx): 3-4 letras +
    // 6 dígitos de fecha + 3 caracteres de homoclave.
    private static readonly Regex RfcRegex =
        new(@"^[A-ZÑ&]{3,4}\d{6}[A-Z0-9]{3}$", RegexOptions.Compiled);

    // OJO -- direcciones corregidas -1 respecto a la "Dirección Modbus" que
    // documenta el manual del Interrogador (secciones 3.2-3.4). Confirmado
    // con hardware real (ModScan, campo NSM): el primer carácter de un
    // string aparecía en la dirección cruda "Dirección Modbus - 1" (que
    // coincide con la columna "Dirección HMI UTD"/RW de esa misma tabla).
    // Fecha/Hora y Medidores NO llevan este ajuste (confirmados correctos
    // tal cual documenta el manual) -- ver CONTEXTONuevo.md sección 3 para
    // el detalle completo de por qué.
    public static readonly IReadOnlyList<CampoSitio> Campos = new[]
    {
        new CampoSitio(nameof(Dispositivo.Rfc), 30, TipoRegistroSitio.String, 13, RfcRegex.IsMatch),
        new CampoSitio(nameof(Dispositivo.Nsm), 43, TipoRegistroSitio.String, 17),
        new CampoSitio(nameof(Dispositivo.Nsue), 60, TipoRegistroSitio.String, 17),
        new CampoSitio(nameof(Dispositivo.Nsut), 77, TipoRegistroSitio.String, 17),
        new CampoSitio(nameof(Dispositivo.Latitud), 94, TipoRegistroSitio.String, 11),
        new CampoSitio(nameof(Dispositivo.Longitud), 105, TipoRegistroSitio.String, 15),
        new CampoSitio(nameof(Dispositivo.UnidadVerificacion), 120, TipoRegistroSitio.UInt16),
        // Dirección conseguida aparte (no está en el manual del
        // Interrogador) -- confirmada con prueba de escritura+relectura
        // (mismo método que NSM): 251 daba un valor que no coincidía con
        // lo recién guardado, 250 sí. Esa prueba original se hizo con un
        // PIN corto (cabe en 16 bits) y llevó a mapear esto como UInt16 de
        // un solo registro -- pero la UTD acepta contraseñas de hasta 9
        // dígitos (hasta 999999999), que no entran en 16 bits. Confirmado
        // con un caso real: al poner "123456789" directo en la UTD, el
        // sistema (que solo leía el registro 250) mostraba "52501" --
        // exactamente 123456789 mod 65536, es decir la palabra BAJA de
        // 123456789 (0x075BCD15 -> bajo=0xCD15=52501, alto=0x075B=1883).
        // Eso indica que la UTD guarda esto como un valor de 32 bits en dos
        // registros consecutivos, 250=palabra baja / 251=palabra alta (por
        // eso 251 "no coincidía" en la prueba original: para un PIN corto
        // la palabra alta vale 0, y en ese momento se interpretó como "esta
        // no es la dirección correcta" en vez de "esta es la otra mitad").
        // Confirmado matemáticamente a partir de una lectura real; falta
        // todavía una prueba de escritura de ida y vuelta con un PIN largo
        // en equipo real para confirmar el orden de palabras al escribir
        // (ver EscribirContrasenaUtdAsync en SiteConfigModbusIO).
        // ExcluirDeSondeoPasivo=true porque también es el PIN de acceso a
        // la app -- ver comentario en CampoSitio arriba.
        new CampoSitio(nameof(Dispositivo.ContrasenaUtd), 250, TipoRegistroSitio.UInt32, LongitudRegistros: 2, ExcluirDeSondeoPasivo: true),

        new CampoSitio(nameof(Dispositivo.SmsNumero), 121, TipoRegistroSitio.String, 10),
        new CampoSitio(nameof(Dispositivo.SmsHoraEnvio), 131, TipoRegistroSitio.UInt16),
        new CampoSitio(nameof(Dispositivo.SmsMinutoEnvio), 132, TipoRegistroSitio.UInt16),

        // Sin tope de largo fijo a pedido (el texto real de estos 4 campos
        // varía caso a caso) -- EscribirCampoAsync ahora escribe dinámico:
        // solo los registros que hacen falta para el valor de cada
        // guardado (su largo + 1 registro en 0 que lo termina), nunca el
        // rango completo de punta a punta. Por eso LongitudRegistros acá ya
        // NO es "cuánto mide el campo" sino un TECHO de seguridad -- el
        // máximo hasta donde puede llegar a escribir un valor largo sin
        // pisar el siguiente campo conocido (con margen justo: dirección
        // del siguiente campo menos la de este). El manual documentaba 17
        // parejo para Usuario/Contraseña/Carpeta, pero eso ya alcanzaba a
        // pisar 2 registros de Carpeta si se escribía una Contraseña de 16-
        // 17 caracteres (183+17=200, Carpeta empieza en 198) -- un bug real
        // que existía desde antes de este cambio, con el escritor viejo
        // (que sí rellenaba con ceros el rango completo en cada guardado,
        // sin importar el largo real). FtpIpServidor es el único sin un
        // campo conocido después para acotarlo -- 40 le da margen bien
        // sobrado sobre casos reales probados (ej. una URL de 31
        // caracteres), pero más allá de eso es territorio no confirmado
        // con hardware real.
        //
        // OJO conocido: un valor de 12+ caracteres hace que el registro de
        // cierre (el 0 que marca dónde termina el texto) caiga justo en el
        // 442 o después -- y el 442 es el contador interno del firmware
        // (ver comentario grande de ValidadorAdicional más arriba) que el
        // equipo sigue pisando solo aunque nosotros lo hayamos dejado en 0
        // al escribir. Puede volver a aparecer basura al final de una IP
        // larga por esto -- no es lo mismo que el bug ya resuelto (ese
        // pasaba SIEMPRE, este solo con 12+ caracteres), pero sigue siendo
        // el mismo registro corrupto de fondo.
        new CampoSitio(nameof(Dispositivo.FtpIpServidor), 430, TipoRegistroSitio.String, 40),
        new CampoSitio(nameof(Dispositivo.FtpUsuario), 148, TipoRegistroSitio.String, 35), // hasta 182; Contraseña empieza en 183
        new CampoSitio(nameof(Dispositivo.FtpContrasena), 183, TipoRegistroSitio.String, 15), // hasta 197; Carpeta empieza en 198
        new CampoSitio(nameof(Dispositivo.FtpCarpeta), 198, TipoRegistroSitio.String, 40), // hasta 237; Hora de envío empieza en 238
        // El manual dice "String 11"/"String 15 caracteres" para estos dos
        // (copiado por error de Latitud/Longitud, un par de filas arriba en
        // la misma tabla) -- confirmado con hardware real que en realidad
        // son registros numéricos de 16 bits simples, igual que en SMS: la
        // propia pantalla física de la UTD muestra el valor crudo del
        // registro sin decodificar ("48 : 53 hrs" en vez de "0 : 5"), y el
        // largo declarado (11/15) hacía que escribir la hora pisara 11
        // registros de golpe, incluyendo el del minuto.
        new CampoSitio(nameof(Dispositivo.FtpHoraEnvio), 238, TipoRegistroSitio.UInt16),
        new CampoSitio(nameof(Dispositivo.FtpMinutoEnvio), 239, TipoRegistroSitio.UInt16),
    };
}

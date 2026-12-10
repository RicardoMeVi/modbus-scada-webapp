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
// se inventa una dirección para ellos. ContrasenaUtd (dirección 250, que
// ModScan muestra como 40251) no venía en el manual del Interrogador.
// Historia: el 2026-12-08 se movió a 249 porque una lectura cruda dio
// 249=1, 250=0 y el usuario creía tener PIN 1. El 2026-12-09 el usuario
// cambió la contraseña a 123 desde el menú de configuración de la propia
// UTD y la lectura cruda quedó 249=0, 250=123, 251=0: la UTD guarda la
// contraseña en 250. El 249 es otra casilla (probablemente donde se
// teclea el PIN en la UTD, y el "1" de antes era lo último tecleado).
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

    // "Escoger" -- variable de la macro fecha_hora.c de la UTD (confirmado
    // por el usuario con la tabla de parámetros de Kinco DTools, 2026-10-13):
    // esa macro corre del lado de la UTD y es la que de verdad decide qué
    // dirección copia, LW10000-10005 (reloj real interno del HMI) <-> 699-706
    // (el bloque que leemos/escribimos por Modbus). Con Escoger=1 copia el
    // reloj real HACIA 699-706 (nos pisa lo que hayamos escrito -- esto es
    // el "revert" que se veía todo el tiempo). Con Escoger=0 copia AL
    // REVÉS: 699-706 hacia el reloj real -- recién ahí lo que escribimos
    // queda grabado de verdad. Nunca lo tocábamos, así que cada guardado
    // dependía de que Escoger ya estuviera en 0 por casualidad -- de ahí
    // la intermitencia. Hay que ponerlo en 0 antes/durante de escribir
    // Día-Segundos y volver a 1 recién después de darle tiempo a la macro
    // de la UTD de correr con Escoger=0 (ver EntrarModoEdicionFechaHoraAsync/
    // SalirModoEdicionFechaHoraAsync).
    public const int RegistroEscogerFechaHora = 715;

    public const int RegistroModoEdicionFechaHora = 716;
    public const int CoilModificarFechaHora = 11;
    
    public const int RegistroComandoEscritura = 27;
    public const int CoilEnvioFtp = 27;
    public const int CoilEnvioSms = 25;
     public const int RegistroFtpTipoMensaje = 24;
    public const int RegistroSmsTipoMensaje = 23;

    // Pantalla "Bitácora"/"Estado USB" del Interrogador Portátil físico --
    // confirmado abriendo el proyecto Kinco real (Kinco DTools) y mirando
    // las propiedades de los componentes de esa pantalla, no por el manual
    // (que documenta "Guardar bitácora"=1001/"Expulsar bitácora"=122 pero
    // sin aclarar que la USB en cuestión es la de la UTD, no la del
    // Interrogador). El manual de usuario del equipo sí confirma que el
    // puerto USB-A físico está en el gabinete de la UTD (componente 4 de
    // "Componentes" del manual), no en el Interrogador portátil (que no
    // tiene puerto USB propio, solo el conector de 5 pines) -- coherente
    // con que esto viaje por Modbus en vez de ser un detalle local del
    // Interrogador.
    //
    // CoilEstadoUsbUtd = 120: confirmado con hardware real (2026-09-30) --
    // barrido de coils 100-139 (endpoint de diagnóstico temporal
    // /diag/coils) con la USB puesta/quitada del puerto de la UTD dos
    // veces seguidas: 120 es el ÚNICO coil del rango que cambia, y cambia
    // exactamente como se espera (true con USB puesta, false sin ella).
    // El proyecto Kinco real mostraba BL1/BL2 apuntando a la dirección 121
    // (status bar "BL1_ PLC0:0X:121") -- un dígito de diferencia con el
    // valor real confirmado por hardware, probablemente el componente
    // correcto quedaba en la casilla de al lado en la grilla del editor y
    // se leyó mal la dirección desde la captura. Antes de eso, un primer
    // intento (componente BL0, dirección 9155) tampoco funcionó: tanto Read
    // Coils como Read Holding Registers en 9155 daban timeout (mientras que
    // otras lecturas, como Alarmas, respondían bien), así que 9155 no era
    // una dirección alcanzable de verdad. La lectura contra hardware real
    // (barrido + toggle físico) es la fuente de verdad acá, no la captura
    // del proyecto Kinco.
    //
    // CoilGuardarBitacoraUtd = 1000 y CoilExpulsarUsbUtd = 121: el manual y
    // el proyecto Kinco documentan 1001 y 122 (componentes SW1/SW2, Bit
    // State Switch, tipo 0X, "System Register" desmarcado), pero esas dos
    // direcciones sufren el mismo desfase -1 ya conocido para el resto del
    // mapa (ver comentario grande arriba de `Campos`, y CoilEstadoUsbUtd:
    // Kinco documentaba 121, la dirección real de cable resultó ser 120).
    // Confirmado con hardware real (2026-09-30), pulsando cada coil
    // candidato con el endpoint de diagnóstico temporal y mirando la
    // reacción física en la UTD/Interrogador: 1000 dispara el loader de
    // "guardando bitácora" (1001 no hizo nada) y 121 expulsa la USB de
    // verdad -- CoilEstadoUsbUtd (120) pasa a false justo después,
    // consistente con que la USB realmente se expulsó (122 no hizo nada).
    public const int CoilEstadoUsbUtd = 120;
    public const int CoilGuardarBitacoraUtd = 1000;
    public const int CoilExpulsarUsbUtd = 121;

    public static readonly IReadOnlySet<string> CamposFechaHora =
        new HashSet<string> { "Día", "Mes", "Año", "Hora", "Minutos", "Segundos" };

    private static readonly Regex RfcRegex =
        new(@"^[A-ZÑ&]{3,4}\d{6}[A-Z0-9]{3}$", RegexOptions.Compiled);

    public static readonly IReadOnlyList<CampoSitio> Campos = new[]
    {
        new CampoSitio(nameof(Dispositivo.Rfc), 30, TipoRegistroSitio.String, 13, RfcRegex.IsMatch),
        new CampoSitio(nameof(Dispositivo.Nsm), 43, TipoRegistroSitio.String, 17),
        new CampoSitio(nameof(Dispositivo.Nsue), 60, TipoRegistroSitio.String, 17),
        new CampoSitio(nameof(Dispositivo.Nsut), 77, TipoRegistroSitio.String, 17),
        new CampoSitio(nameof(Dispositivo.Latitud), 94, TipoRegistroSitio.String, 11),
        new CampoSitio(nameof(Dispositivo.Longitud), 105, TipoRegistroSitio.String, 15),
        new CampoSitio(nameof(Dispositivo.UnidadVerificacion), 120, TipoRegistroSitio.UInt16),
        new CampoSitio(nameof(Dispositivo.ContrasenaUtd), 250, TipoRegistroSitio.UInt32, LongitudRegistros: 2, ExcluirDeSondeoPasivo: true),
        new CampoSitio(nameof(Dispositivo.SmsNumero), 121, TipoRegistroSitio.String, 10),
        new CampoSitio(nameof(Dispositivo.SmsHoraEnvio), 131, TipoRegistroSitio.UInt16),
        new CampoSitio(nameof(Dispositivo.SmsMinutoEnvio), 132, TipoRegistroSitio.UInt16),
        new CampoSitio(nameof(Dispositivo.FtpIpServidor), 430, TipoRegistroSitio.String, 40),
        new CampoSitio(nameof(Dispositivo.FtpUsuario), 148, TipoRegistroSitio.String, 35), 
        new CampoSitio(nameof(Dispositivo.FtpContrasena), 183, TipoRegistroSitio.String, 15), 
        new CampoSitio(nameof(Dispositivo.FtpCarpeta), 198, TipoRegistroSitio.String, 40),
        new CampoSitio(nameof(Dispositivo.FtpHoraEnvio), 238, TipoRegistroSitio.UInt16),
        new CampoSitio(nameof(Dispositivo.FtpMinutoEnvio), 239, TipoRegistroSitio.UInt16),
    };
}

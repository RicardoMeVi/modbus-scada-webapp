using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Data;
using ModbusScada.Api.Models;
using ModbusScada.Api.Services;
using ModbusScada.Api.Services.Modbus;

namespace ModbusScada.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DispositivosController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IModbusWriter _modbusWriter;
    private readonly ISiteConfigWriter _siteConfigWriter;
    private readonly IPuertoSerialDetector _puertoDetector;
    private readonly IModbusConnectionFactory _connectionFactory;

    public DispositivosController(
        AppDbContext db,
        IModbusWriter modbusWriter,
        ISiteConfigWriter siteConfigWriter,
        IPuertoSerialDetector puertoDetector,
        IModbusConnectionFactory connectionFactory)
    {
        _db = db;
        _modbusWriter = modbusWriter;
        _siteConfigWriter = siteConfigWriter;
        _puertoDetector = puertoDetector;
        _connectionFactory = connectionFactory;
    }

    [HttpGet]
    public async Task<ActionResult<List<Dispositivo>>> GetAll([FromServices] SesionVerificacion sesion)
    {
        var dispositivos = await _db.Dispositivos.AsNoTracking().Include(d => d.Registros).ToListAsync();
        dispositivos.ForEach(d => OcultarContrasenaSinSesion(d, sesion));
        return dispositivos;
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<Dispositivo>> GetById(int id, [FromServices] SesionVerificacion sesion)
    {
        var dispositivo = await _db.Dispositivos.AsNoTracking().Include(d => d.Registros)
            .FirstOrDefaultAsync(d => d.Id == id);

        if (dispositivo is null)
        {
            return NotFound();
        }

        OcultarContrasenaSinSesion(dispositivo, sesion);
        return dispositivo;
    }

    // Sin sesión abierta con la contraseña, la propia contraseña no sale:
    // antes bastaba abrir /api/dispositivos en un navegador para leerla.
    // AsNoTracking arriba: el cambio es solo en la respuesta, nunca llega a
    // la base.
    private void OcultarContrasenaSinSesion(Dispositivo dispositivo, SesionVerificacion sesion)
    {
        if (!sesion.EsValida(Request))
        {
            dispositivo.ContrasenaUtd = null;
        }
    }

    [HttpPost]
    [RequiereSesion]
    public async Task<ActionResult<Dispositivo>> Create(Dispositivo dispositivo)
    {
        _db.Dispositivos.Add(dispositivo);
        await _db.SaveChangesAsync();
        return CreatedAtAction(nameof(GetById), new { id = dispositivo.Id }, dispositivo);
    }

    // Actualiza los datos de identificación del sitio (pantalla "Datos del
    // sitio" del HMI físico): NSM, NSUE, NSUT, RFC, Unidad de verificación,
    // Contraseña UTD y coordenadas -- tienen registros Modbus reales (ver
    // SiteRegisterMap). Todo o nada: se escribe en el equipo ANTES de
    // persistir local; si el equipo no confirma, no se guarda nada.
    [HttpPut("{id:int}/datos-sitio")]
    [RequiereSesion]
    public async Task<IActionResult> ActualizarDatosSitio(int id, [FromBody] DatosSitioRequest request)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(id);
        if (dispositivo is null)
        {
            return NotFound();
        }

        // Qué reescribir en el equipo lo decide el frontend (qué tocó el
        // técnico de verdad), no un diff contra `dispositivo` -- esa
        // entidad la sigue pisando ModbusPollingService en segundo plano
        // (relee la config real del equipo cada ~75s), así que diffear
        // contra ella podía marcar como "modificado" un campo que el
        // técnico nunca tocó (glitch de bus, o un cambio real hecho en otro
        // lado) y reescribirlo de más -- sumando un punto de falla al
        // guardado todo-o-nada cuanto más tiempo pasaba el formulario
        // abierto sin guardar.
        var camposModificados = (request.CamposModificados ?? new List<string>()).ToHashSet();

        // El NSUT es la llave del nombre del
        // aprovechamiento (ver Models/NombrePozo.cs): si se cambia, el
        // nombre se tiene que ir con él. Se toma el anterior antes de
        // pisarlo.
        var nsutAnterior = dispositivo.Nsut;

        var vaciados = CamposQueSeVacian(dispositivo, camposModificados,
            (nameof(Dispositivo.Nsm), request.Nsm),
            (nameof(Dispositivo.Nsue), request.Nsue),
            (nameof(Dispositivo.Nsut), request.Nsut),
            (nameof(Dispositivo.Rfc), request.Rfc),
            (nameof(Dispositivo.UnidadVerificacion), request.UnidadVerificacion),
            (nameof(Dispositivo.ContrasenaUtd), request.ContrasenaUtd),
            (nameof(Dispositivo.Latitud), request.Latitud),
            (nameof(Dispositivo.Longitud), request.Longitud));
        if (vaciados.Count > 0)
        {
            return CampoVacio(vaciados);
        }

        dispositivo.Nsm = request.Nsm;
        dispositivo.Nsue = request.Nsue;
        dispositivo.Nsut = request.Nsut;
        dispositivo.Rfc = request.Rfc;
        dispositivo.UnidadVerificacion = request.UnidadVerificacion;
        dispositivo.ContrasenaUtd = request.ContrasenaUtd;
        dispositivo.Latitud = request.Latitud;
        dispositivo.Longitud = request.Longitud;

        if (!await _siteConfigWriter.EscribirAsync(dispositivo, camposModificados))
        {
            return StatusCode(StatusCodes.Status502BadGateway, "El equipo no confirmó la escritura. No se guardó nada.");
        }

        if (camposModificados.Contains(nameof(Dispositivo.Nsut)))
        {
            await MoverNombreAprovechamientoAsync(nsutAnterior, dispositivo.Nsut);
        }

        await _db.SaveChangesAsync();
        return NoContent();
    }

    // Un campo tocado que llega vacío, cuando el equipo sí tiene un valor.
    // Vacío para la escritura significa "no hay qué escribir"
    // (SiteConfigModbusIO salta los null): antes se respondía "guardado"
    // sin tocar la UTD, la pantalla quedaba en blanco y el valor real
    // reaparecía en la siguiente lectura. Borrar un dato ya capturado casi
    // siempre es un error (y una Contraseña UTD vacía dejaría el equipo sin
    // acceso), así que se rechaza. Si el equipo tampoco tiene valor
    // (UTD de fábrica), no se bloquea nada: ahí no se está borrando nada.
    private static List<string> CamposQueSeVacian(
        Dispositivo dispositivo, HashSet<string> camposModificados, params (string Propiedad, object? Nuevo)[] nuevos)
    {
        var vaciados = new List<string>();
        foreach (var (propiedad, nuevo) in nuevos)
        {
            if (!camposModificados.Contains(propiedad) || !EstaVacio(nuevo))
            {
                continue;
            }

            var actual = typeof(Dispositivo).GetProperty(propiedad)!.GetValue(dispositivo);
            if (!EstaVacio(actual))
            {
                vaciados.Add(propiedad);
            }
        }

        return vaciados;
    }

    private static bool EstaVacio(object? valor) => valor is null || (valor is string s && string.IsNullOrWhiteSpace(s));

    private ObjectResult CampoVacio(List<string> campos) =>
        BadRequest(new { motivo = "campo_vacio", campos });

    // Solo después de que el equipo confirmó el nuevo NSUT (arriba): el
    // nombre pasa al nuevo y deja libre el anterior, que vuelve a mostrar
    // el genérico. Si el nuevo ya tenía un nombre propio, gana el que se
    // viene trayendo, que es el que el técnico está viendo en esta sesión.
    //
    // Si alguno de los dos es de relleno (vacío, "0000", "N/A"... ver
    // NsutValido) no se mueve nada: de uno de relleno nunca hay nombre que
    // traer, y a uno de relleno no se le asigna.
    private async Task MoverNombreAprovechamientoAsync(string? anteriorLeido, string? nuevoLeido)
    {
        var anterior = NsutValido.Llave(anteriorLeido);
        var nueva = NsutValido.Llave(nuevoLeido);
        if (anterior is null || nueva is null || anterior == nueva)
        {
            return;
        }

        var origen = await _db.NombresPozo.FindAsync(anterior);
        if (origen is null)
        {
            return;
        }

        var destino = await _db.NombresPozo.FindAsync(nueva);
        if (destino is null)
        {
            _db.NombresPozo.Add(new NombrePozo { Nsut = nueva, Nombre = origen.Nombre });
        }
        else
        {
            destino.Nombre = origen.Nombre;
        }

        _db.NombresPozo.Remove(origen);
    }

    // Actualiza la configuración de SMS (pantalla "SMS" del HMI físico):
    // número de teléfono, hora/minuto de envío automático y tipo de
    // mensaje (1 = UV, 3 = prueba). Mismo patrón todo-o-nada que
    // ActualizarDatosSitio.
    [HttpPut("{id:int}/sms")]
    [RequiereSesion]
    public async Task<IActionResult> ActualizarSms(int id, [FromBody] SmsRequest request)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(id);
        if (dispositivo is null)
        {
            return NotFound();
        }

        // Ver comentario grande en ActualizarDatosSitio sobre por qué esto
        // ya no es un diff contra `dispositivo`.
        var camposModificados = (request.CamposModificados ?? new List<string>()).ToHashSet();

        var vaciados = CamposQueSeVacian(dispositivo, camposModificados,
            (nameof(Dispositivo.SmsNumero), request.Numero),
            (nameof(Dispositivo.SmsHoraEnvio), request.HoraEnvio),
            (nameof(Dispositivo.SmsMinutoEnvio), request.MinutoEnvio));
        if (vaciados.Count > 0)
        {
            return CampoVacio(vaciados);
        }

        dispositivo.SmsNumero = request.Numero;
        dispositivo.SmsHoraEnvio = request.HoraEnvio;
        dispositivo.SmsMinutoEnvio = request.MinutoEnvio;
        dispositivo.SmsTipoMensaje = request.TipoMensaje;

        if (!await _siteConfigWriter.EscribirAsync(dispositivo, camposModificados))
        {
            return StatusCode(StatusCodes.Status502BadGateway, "El equipo no confirmó la escritura. No se guardó nada.");
        }

        await _db.SaveChangesAsync();
        return NoContent();
    }

    // Dispara un envío de SMS real y ahora (Coil EnvioSMS, función Modbus
    // 05, + el registro de tipo de mensaje) -- distinto de guardar la
    // configuración de arriba (PUT .../sms). Mismo patrón que EnviarFtp
    // más abajo: no persiste nada, solo dos escrituras al equipo. Coil sin
    // confirmar todavía con hardware real (ver CONTEXTONuevo.md sección
    // 3.4 y SiteRegisterMap.CoilEnvioSms/RegistroSmsTipoMensaje).
    [HttpPost("{id:int}/sms/enviar")]
    [RequiereSesion]
    public async Task<IActionResult> EnviarSms(int id, [FromBody] EnviarMensajeRequest request)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(id);
        if (dispositivo is null)
        {
            return NotFound();
        }

        if (!await _siteConfigWriter.DispararEnvioSmsAsync(dispositivo, request.TipoMensaje))
        {
            return StatusCode(StatusCodes.Status502BadGateway, "El equipo no confirmó el envío de SMS.");
        }

        return NoContent();
    }

    // Actualiza la configuración de FTP (pantalla "FTP" del HMI físico):
    // IP servidor, usuario, contraseña, carpeta, hora/minuto de envío
    // automático y tipo de mensaje. Mismo patrón todo-o-nada que los dos
    // anteriores.
    [HttpPut("{id:int}/ftp")]
    [RequiereSesion]
    public async Task<IActionResult> ActualizarFtp(int id, [FromBody] FtpRequest request)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(id);
        if (dispositivo is null)
        {
            return NotFound();
        }

        // Ver comentario grande en ActualizarDatosSitio sobre por qué esto
        // ya no es un diff contra `dispositivo`.
        var camposModificados = (request.CamposModificados ?? new List<string>()).ToHashSet();

        var vaciados = CamposQueSeVacian(dispositivo, camposModificados,
            (nameof(Dispositivo.FtpIpServidor), request.IpServidor),
            (nameof(Dispositivo.FtpUsuario), request.Usuario),
            (nameof(Dispositivo.FtpContrasena), request.Contrasena),
            (nameof(Dispositivo.FtpCarpeta), request.Carpeta),
            (nameof(Dispositivo.FtpHoraEnvio), request.HoraEnvio),
            (nameof(Dispositivo.FtpMinutoEnvio), request.MinutoEnvio));
        if (vaciados.Count > 0)
        {
            return CampoVacio(vaciados);
        }

        dispositivo.FtpIpServidor = request.IpServidor;
        dispositivo.FtpUsuario = request.Usuario;
        dispositivo.FtpContrasena = request.Contrasena;
        dispositivo.FtpCarpeta = request.Carpeta;
        dispositivo.FtpHoraEnvio = request.HoraEnvio;
        dispositivo.FtpMinutoEnvio = request.MinutoEnvio;
        dispositivo.FtpTipoMensaje = request.TipoMensaje;

        if (!await _siteConfigWriter.EscribirAsync(dispositivo, camposModificados))
        {
            return StatusCode(StatusCodes.Status502BadGateway, "El equipo no confirmó la escritura. No se guardó nada.");
        }

        await _db.SaveChangesAsync();
        return NoContent();
    }

    // Dispara un envío de FTP real y ahora (Coil EnvioFTP, función Modbus
    // 05, + el registro de tipo de mensaje) -- distinto de guardar la
    // configuración de arriba (PUT .../ftp). No persiste nada en la base:
    // no hay ningún campo que cambie, solo dos escrituras al equipo. Ver
    // CONTEXTONuevo.md sección 3.3 y el comentario junto a
    // SiteRegisterMap.CoilEnvioFtp/RegistroFtpTipoMensaje.
    [HttpPost("{id:int}/ftp/enviar")]
    [RequiereSesion]
    public async Task<IActionResult> EnviarFtp(int id, [FromBody] EnviarMensajeRequest request)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(id);
        if (dispositivo is null)
        {
            return NotFound();
        }

        if (!await _siteConfigWriter.DispararEnvioFtpAsync(dispositivo, request.TipoMensaje))
        {
            return StatusCode(StatusCodes.Status502BadGateway, "El equipo no confirmó el envío de FTP.");
        }

        return NoContent();
    }

    // Actualiza los datos de conexión Modbus (IP, puerto, slave id, TCP/RTU,
    // puerto serial) -- pantalla "Conexión" del sidebar. Sin escritura real
    // (a diferencia de los tres de arriba): esto es transporte, no algo que
    // el equipo pueda confirmar.
    [HttpPut("{id:int}/conexion")]
    public async Task<IActionResult> ActualizarConexion(int id, [FromBody] ConexionRequest request)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(id);
        if (dispositivo is null)
        {
            return NotFound();
        }

        // ModbusConnectionFactory cachea la conexión serial por nombre de
        // puerto (no por dispositivo) -- sin esto, cambiar de puerto acá
        // solo tocaba la base de datos, pero el sondeo de fondo seguía
        // usando el SerialPort viejo (o uno abierto contra un puerto que ya
        // no es el configurado) hasta que algún reintento lo diera por
        // muerto solo. Confirmado con hardware real: después de desconectar
        // y reconectar el cable físico y volver a guardar el puerto
        // correcto, "Detectar automáticamente" encontraba el equipo al
        // toque (prueba aparte, sin este caché) pero el resto de la app
        // seguía mostrando "Desconectado" varios minutos. Cerrando acá el
        // puerto viejo Y el nuevo (por si el nuevo también tenía una
        // conexión cacheada de una sesión anterior rota), el próximo
        // sondeo siempre abre un SerialPort limpio.
        if (!string.IsNullOrEmpty(dispositivo.PuertoSerial) && dispositivo.PuertoSerial != request.PuertoSerial)
        {
            _connectionFactory.CerrarConexionRtu(dispositivo.PuertoSerial);
        }
        if (!string.IsNullOrEmpty(request.PuertoSerial))
        {
            _connectionFactory.CerrarConexionRtu(request.PuertoSerial);
        }

        dispositivo.Nombre = request.Nombre;
        dispositivo.IpAddress = request.IpAddress;
        dispositivo.Puerto = request.Puerto;
        dispositivo.SlaveId = request.SlaveId;
        dispositivo.Conexion = request.Conexion;
        dispositivo.PuertoSerial = request.PuertoSerial;

        await _db.SaveChangesAsync();
        return NoContent();
    }

    // Puertos COM que Windows ve conectados ahora mismo -- respaldo manual
    // para cuando la detección automática (abajo) no encuentra nada.
    [HttpGet("puertos-disponibles")]
    public ActionResult<IReadOnlyList<string>> GetPuertosDisponibles()
    {
        return Ok(_puertoDetector.ListarPuertosDisponibles());
    }

    // Prueba cada puerto COM disponible con una lectura Modbus real hasta
    // encontrar el que responde -- ver PuertoSerialDetector. Puede tardar
    // unos segundos si hay varios puertos para probar.
    [HttpPost("{id:int}/detectar-puerto")]
    public async Task<ActionResult<DetectarPuertoResponse>> DetectarPuerto(int id, CancellationToken ct)
    {
        var dispositivo = await _db.Dispositivos.FindAsync([id], ct);
        if (dispositivo is null)
        {
            return NotFound();
        }

        // Con el candado del dispositivo tomado (el sondeo y el latido no
        // tocan el bus mientras tanto) y la conexión del sondeo cerrada: si
        // no, el puerto donde SÍ está la UTD lo tiene abierto la propia app,
        // no se puede volver a abrir para probarlo, y la detección decía "no
        // encontrado" con la UTD conectada. El próximo ciclo del sondeo lo
        // vuelve a abrir solo.
        // Todos, no solo el guardado: puede haber quedado abierto otro COM
        // (ver CerrarTodasLasConexionesRtu).
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        _connectionFactory.CerrarTodasLasConexionesRtu();

        var puertoEncontrado = await _puertoDetector.DetectarAsync(dispositivo.SlaveId, dispositivo.PuertoSerial, ct);
        return new DetectarPuertoResponse(puertoEncontrado is not null, puertoEncontrado);
    }

    // Estado de alarmas: registro 15 (bits 0-4) + registro 29 (bit 0, IHM).
    // Reutiliza el último valor ya leído por el sondeo normal en vez de abrir
    // una conexión aparte -- requiere registros "Alarmas"/"Alarma IHM" (ver
    // PlaceholderDeviceSeeder). Polaridad (1 = activa) asumida,
    // sin confirmar contra hardware real.
    [HttpGet("{id:int}/alarmas")]
    public async Task<ActionResult<AlarmasResponse>> GetAlarmas(int id)
    {
        var dispositivo = await _db.Dispositivos.Include(d => d.Registros).FirstOrDefaultAsync(d => d.Id == id);
        if (dispositivo is null)
        {
            return NotFound();
        }

        return await ObtenerAlarmasAsync(dispositivo);
    }

    private async Task<AlarmasResponse> ObtenerAlarmasAsync(Dispositivo dispositivo)
    {
        var registroAlarmas = dispositivo.Registros.FirstOrDefault(r => r.Nombre == "Alarmas");
        var registroIhm = dispositivo.Registros.FirstOrDefault(r => r.Nombre == "Alarma IHM");

        double? valorAlarmas = await UltimoValorAsync(registroAlarmas);
        double? valorIhm = await UltimoValorAsync(registroIhm);

        return new AlarmasResponse(
            Alimentacion: BitOSinDato(valorAlarmas, 0),
            Bateria: BitOSinDato(valorAlarmas, 1),
            ComunicacionTxCaudal: BitOSinDato(valorAlarmas, 2),
            GsmConectado: BitOSinDato(valorAlarmas, 3),
            GprsConectado: BitOSinDato(valorAlarmas, 4),
            Ihm: BitOSinDato(valorIhm, 0));
    }

    // "Foto" del sitio al momento de la visita: configuración actual +
    // últimas lecturas + estado de alarmas, para que un técnico se la lleve
    // como constancia sin depender de que otra notebook tenga la misma base
    // de datos local (cada notebook guarda su propio historial, no se
    // comparte entre equipos -- ver EJECUTABLE-CAMPO.md). Deliberadamente
    // NO incluye contraseñas (ContrasenaUtd, FtpContrasena): es un reporte
    // pensado para compartirse (correo, WhatsApp), no debe llevar
    // credenciales en texto plano.
    [HttpGet("{id:int}/reporte")]
    public async Task<ActionResult<ReporteSitioResponse>> GetReporte(int id)
    {
        var dispositivo = await _db.Dispositivos.Include(d => d.Registros).FirstOrDefaultAsync(d => d.Id == id);
        if (dispositivo is null)
        {
            return NotFound();
        }

        var alarmas = await ObtenerAlarmasAsync(dispositivo);

        var ultimasLecturas = new List<LecturaRegistroReporte>();
        foreach (var registro in dispositivo.Registros)
        {
            var lectura = await _db.LecturasHistoricas
                .Where(l => l.RegistroModbusId == registro.Id)
                .OrderByDescending(l => l.Timestamp)
                .FirstOrDefaultAsync();

            ultimasLecturas.Add(new LecturaRegistroReporte(
                registro.Nombre, lectura?.Valor, registro.Unidad, lectura?.Timestamp));
        }

        return new ReporteSitioResponse(
            dispositivo.Nombre,
            DateTime.UtcNow,
            dispositivo.IpAddress,
            dispositivo.Puerto,
            dispositivo.SlaveId,
            dispositivo.Conexion,
            dispositivo.PuertoSerial,
            dispositivo.Nsm,
            dispositivo.Nsue,
            dispositivo.Nsut,
            dispositivo.Rfc,
            dispositivo.UnidadVerificacion,
            dispositivo.Latitud,
            dispositivo.Longitud,
            dispositivo.SmsNumero,
            dispositivo.SmsHoraEnvio,
            dispositivo.SmsMinutoEnvio,
            dispositivo.SmsTipoMensaje,
            dispositivo.FtpIpServidor,
            dispositivo.FtpUsuario,
            dispositivo.FtpCarpeta,
            dispositivo.FtpHoraEnvio,
            dispositivo.FtpMinutoEnvio,
            dispositivo.FtpTipoMensaje,
            dispositivo.ConfiguracionSitioLeidaEn,
            alarmas,
            ultimasLecturas);
    }

    // null explícito cuando todavía no hay ninguna lectura (equipo recién
    // configurado, o inalcanzable) -- distinto de "bit en 0". Sin esto, "sin
    // dato" y "sin alarma" se veían idénticos (ambos en verde), que es
    // justo la inconsistencia que se vio al probar contra RTU sin equipo
    // conectado: todo aparecía "Conectado" en vez de "sin dato".
    private static bool? BitOSinDato(double? valorRegistro, int bit) =>
        valorRegistro is null ? null : ModbusStringCodec.GetBit((ushort)valorRegistro.Value, bit);

    private async Task<double?> UltimoValorAsync(RegistroModbus? registro)
    {
        if (registro is null)
        {
            return null;
        }

        var lectura = await _db.LecturasHistoricas
            .Where(l => l.RegistroModbusId == registro.Id)
            .OrderByDescending(l => l.Timestamp)
            .FirstOrDefaultAsync();

        return lectura?.Valor;
    }

    [HttpGet("{id:int}/lecturas")]
    public async Task<ActionResult<List<LecturaHistorica>>> GetLecturas(int id, [FromQuery] int limite = 100)
    {
        return await _db.LecturasHistoricas
            .Where(l => l.RegistroModbus!.DispositivoId == id)
            .OrderByDescending(l => l.Timestamp)
            .Take(limite)
            .ToListAsync();
    }

    // Escribe un parámetro (Coil o Holding Register) del dispositivo, igual
    // que mover un valor desde el panel HMI físico (Kinco/ICH). Solo estas
    // dos tablas son escribibles en Modbus (funciones 05 y 06).
    [HttpPost("{dispositivoId:int}/registros/{registroId:int}/valor")]
    [RequiereSesion]
    public async Task<IActionResult> EscribirValor(int dispositivoId, int registroId, [FromBody] EscribirValorRequest request)
    {
        var registro = await _db.RegistrosModbus
            .Include(r => r.Dispositivo)
            .FirstOrDefaultAsync(r => r.Id == registroId && r.DispositivoId == dispositivoId);

        if (registro is null)
        {
            return NotFound();
        }

        if (registro.Tabla is not (TipoTablaModbus.Coil or TipoTablaModbus.HoldingRegister))
        {
            return BadRequest("Este registro es de solo lectura.");
        }

        var sostenido = await _modbusWriter.EscribirAsync(registro.Dispositivo!, registro, request.Valor);
        if (!sostenido)
        {
            return StatusCode(StatusCodes.Status502BadGateway,
                "El equipo no sostuvo el cambio (lo revirtió poco después de escribirlo).");
        }
        return NoContent();
    }

    // EXPERIMENTAL, a pedido: primer paso del flujo real de dos pasos para
    // Fecha/Hora -- calcado del switch físico "Modificar"/"Guardar" de la
    // UTD real. Entra en modo edición (candado 26 + Coil 11) sin escribir
    // ningún campo. El frontend recién después de esto desbloquea los
    // inputs de Fecha/Hora para editar. Ver IModbusWriter.EntrarModoEdicionFechaHoraAsync.
    [HttpPost("{dispositivoId:int}/fecha-hora/modificar")]
    [RequiereSesion]
    public async Task<IActionResult> ModificarFechaHora(int dispositivoId)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(dispositivoId);
        if (dispositivo is null)
        {
            return NotFound();
        }

        if (!await _modbusWriter.EntrarModoEdicionFechaHoraAsync(dispositivo))
        {
            return StatusCode(StatusCodes.Status502BadGateway, "El equipo no confirmó el modo edición.");
        }

        return NoContent();
    }

    // Segundo paso: escribe todos los campos editados en la sesión que
    // abrió ModificarFechaHora de arriba, y sale del modo edición. Devuelve
    // 502 con los nombres de los campos que no se sostuvieron si alguno
    // revirtió -- mismo criterio "todo o nada honesto" que el resto de la
    // app (nunca contesta "guardado OK" si en realidad no quedó).
    [HttpPost("{dispositivoId:int}/fecha-hora/guardar")]
    [RequiereSesion]
    public async Task<IActionResult> GuardarFechaHora(int dispositivoId, [FromBody] GuardarFechaHoraRequest request)
    {
        var dispositivo = await _db.Dispositivos.Include(d => d.Registros).FirstOrDefaultAsync(d => d.Id == dispositivoId);
        if (dispositivo is null)
        {
            return NotFound();
        }

        var cambios = new List<(RegistroModbus Registro, double Valor)>();
        foreach (var campo in request.Campos)
        {
            var registro = dispositivo.Registros.FirstOrDefault(r => r.Id == campo.RegistroId);
            if (registro is null)
            {
                return NotFound($"El registro {campo.RegistroId} no existe en este dispositivo.");
            }
            cambios.Add((registro, campo.Valor));
        }

        var noSostenidos = await _modbusWriter.GuardarFechaHoraAsync(dispositivo, cambios);
        if (noSostenidos.Count > 0)
        {
            return StatusCode(StatusCodes.Status502BadGateway,
                $"El equipo no sostuvo el cambio en: {string.Join(", ", noSostenidos)}.");
        }

        return NoContent();
    }

    // Pantalla "Bitácora"/"Estado USB" -- la memoria USB está en el puerto
    // USB-A de la UTD, no en la notebook (ver SiteRegisterMap.CoilEstadoUsbUtd
    // para el detalle de cómo se confirmó esto contra el proyecto Kinco real
    // del Interrogador Portátil). Indicador global del topbar (IndicadorUsb),
    // sondeado igual que Alarmas.
    [HttpGet("{dispositivoId:int}/usb")]
    public async Task<ActionResult<UsbUtdResponse>> GetUsbUtd(int dispositivoId)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(dispositivoId);
        if (dispositivo is null)
        {
            return NotFound();
        }

        try
        {
            var detectada = await _modbusWriter.LeerEstadoUsbUtdAsync(dispositivo);
            return new UsbUtdResponse(detectada, null);
        }
        catch (Exception ex)
        {
            // Equipo desconectado u otro error de comunicación -- "sin dato"
            // honesto en vez de asumir que no hay USB. El motivo va en la
            // respuesta (no solo logueado) porque el .exe empaquetado corre
            // sin consola visible -- así se puede diagnosticar con un curl
            // directo en vez de tener que ir a buscar logs que no existen.
            return new UsbUtdResponse(null, ex.Message);
        }
    }

    [HttpPost("{dispositivoId:int}/usb/guardar-bitacora")]
    [RequiereSesion]
    public async Task<IActionResult> GuardarBitacoraUtd(int dispositivoId)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(dispositivoId);
        if (dispositivo is null)
        {
            return NotFound();
        }

        if (!await _modbusWriter.GuardarBitacoraUtdAsync(dispositivo))
        {
            return StatusCode(StatusCodes.Status502BadGateway, "El equipo no confirmó el guardado de la bitácora.");
        }

        return NoContent();
    }

    [HttpPost("{dispositivoId:int}/usb/expulsar")]
    [RequiereSesion]
    public async Task<IActionResult> ExpulsarUsbUtd(int dispositivoId)
    {
        var dispositivo = await _db.Dispositivos.FindAsync(dispositivoId);
        if (dispositivo is null)
        {
            return NotFound();
        }

        if (!await _modbusWriter.ExpulsarUsbUtdAsync(dispositivo))
        {
            return StatusCode(StatusCodes.Status502BadGateway, "El equipo no confirmó la expulsión de la USB.");
        }

        return NoContent();
    }
}

public record EscribirValorRequest(double Valor);

// Body de POST .../fecha-hora/guardar.
public record CampoFechaHora(int RegistroId, double Valor);
public record GuardarFechaHoraRequest(List<CampoFechaHora> Campos);

// CamposModificados: nombres de columna de Dispositivo (nameof(Dispositivo.X),
// ver SiteRegisterMap) que el técnico tocó de verdad en el formulario -- ver
// comentario grande en DispositivosController.ActualizarDatosSitio.
public record DatosSitioRequest(
    string? Nsm,
    string? Nsue,
    string? Nsut,
    string? Rfc,
    string? UnidadVerificacion,
    string? ContrasenaUtd,
    string? Latitud,
    string? Longitud,
    List<string>? CamposModificados);

public record SmsRequest(
    string? Numero,
    int? HoraEnvio,
    int? MinutoEnvio,
    int? TipoMensaje,
    List<string>? CamposModificados);

public record FtpRequest(
    string? IpServidor,
    string? Usuario,
    string? Contrasena,
    string? Carpeta,
    string? HoraEnvio,
    string? MinutoEnvio,
    int? TipoMensaje,
    List<string>? CamposModificados);

// Body de POST .../ftp/enviar y .../sms/enviar -- 1 (UV) o 3 (Prueba),
// igual que TipoMensaje de arriba.
public record EnviarMensajeRequest(int TipoMensaje);

public record AlarmasResponse(
    bool? Alimentacion,
    bool? Bateria,
    bool? ComunicacionTxCaudal,
    bool? GsmConectado,
    bool? GprsConectado,
    bool? Ihm);

public record ConexionRequest(
    string Nombre,
    string? IpAddress,
    int Puerto,
    byte SlaveId,
    TipoConexion Conexion,
    string? PuertoSerial);

public record DetectarPuertoResponse(bool Encontrado, string? PuertoSerial);

// Detectada null = no se pudo consultar (equipo desconectado u otro error
// de comunicación), distinto de "false" (sí se consultó, no hay USB).
public record UsbUtdResponse(bool? Detectada, string? Motivo);

public record LecturaRegistroReporte(string Nombre, double? Valor, string? Unidad, DateTime? Timestamp);

public record ReporteSitioResponse(
    string Nombre,
    DateTime GeneradoEn,
    string? IpAddress,
    int Puerto,
    byte SlaveId,
    TipoConexion Conexion,
    string? PuertoSerial,
    string? Nsm,
    string? Nsue,
    string? Nsut,
    string? Rfc,
    string? UnidadVerificacion,
    string? Latitud,
    string? Longitud,
    string? SmsNumero,
    int? SmsHoraEnvio,
    int? SmsMinutoEnvio,
    int? SmsTipoMensaje,
    string? FtpIpServidor,
    string? FtpUsuario,
    string? FtpCarpeta,
    string? FtpHoraEnvio,
    string? FtpMinutoEnvio,
    int? FtpTipoMensaje,
    DateTime? ConfiguracionSitioLeidaEn,
    AlarmasResponse Alarmas,
    List<LecturaRegistroReporte> UltimasLecturas);

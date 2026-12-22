using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Data;
using ModbusScada.Api.Models;
using ModbusScada.Api.Services;

namespace ModbusScada.Api.Controllers;

[ApiController]
[Route("api/verificacion")]
public class VerificacionController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IModbusWriter _modbusWriter;
    private readonly ILogger<VerificacionController> _logger;
    private readonly SesionVerificacion _sesion;

    public VerificacionController(AppDbContext db, IModbusWriter modbusWriter, ILogger<VerificacionController> logger, SesionVerificacion sesion)
    {
        _db = db;
        _modbusWriter = modbusWriter;
        _logger = logger;
        _sesion = sesion;
    }

    // El PIN de este modal es el mismo campo "Contraseña UTD" de "Datos del
    // sitio" (ContrasenaUtd, dirección Modbus 250 -- ver SiteRegisterMap.cs)
    // -- no un valor de configuración aparte. Se borra a propósito en cada
    // arranque del backend (ver Program.cs, OlvidarContrasenaUtdAlArrancar):
    // la misma notebook de campo configura pozos distintos en visitas
    // distintas, así que un ContrasenaUtd que sobreviviera al cierre de la
    // app sería el PIN de OTRO pozo la próxima vez que se conecte a un
    // equipo distinto. Por eso NO hay fallback a un valor por defecto acá
    // -- sin una lectura real y reciente del equipo (ver
    // SiteConfigModbusIO.VerificarCambioDeContrasenaAsync), ContrasenaUtd
    // es null y ningún PIN valida, ni siquiera el "1" de fábrica. El
    // frontend ya exige conexión real con el equipo antes de dejar
    // intentar (ver PantallaSitio.jsx) -- acá se corta el otro lado: un PIN
    // correcto por sí solo no alcanza sin una confirmación del equipo
    // conectado AHORA.
    [HttpPost("validar")]
    public async Task<IActionResult> Validar([FromBody] ValidarPinRequest request)
    {
        var dispositivo = await _db.Dispositivos.FirstOrDefaultAsync();

        // Distingue "todavía no sincronizamos el PIN real del equipo tras
        // un arranque/reconexión" (ContrasenaUtd null, ver comentario
        // grande arriba) de "el PIN que tecleó no es el que tiene el
        // equipo" -- antes los dos devolvían 401 sin más, y el frontend
        // mostraba "PIN incorrecto" en ambos casos, aunque el usuario
        // hubiera tecleado el PIN correcto: solo hacía falta esperar a que
        // VerificarCambioDeContrasenaAsync confirme el valor (~10s, dos
        // ciclos de sondeo). Ver ModalVerificacion.jsx para el mensaje
        // distinto que usa cada motivo.
        if (dispositivo?.ContrasenaUtd is null)
        {
            return Unauthorized(new { motivo = "sin_confirmar" });
        }

        if (request.Pin != dispositivo.ContrasenaUtd)
        {
            return Unauthorized(new { motivo = "incorrecto" });
        }

        // Toma el candado de escritura (registro 26) y lo deja sostenido
        // para toda la sesión -- ver SiteConfigModbusIO.IniciarSesionEscrituraAsync.
        // Best-effort a propósito: si el equipo no responde justo en este
        // instante, no tiene sentido bloquear el ingreso por esto -- cada
        // escritura puntual sigue teniendo su propio candado de respaldo.
        //
        // Antes esto se esperaba (con un tope de 6s) antes de responder, lo
        // que hacía que validar el PIN se sintiera lento cada vez que el
        // candado estaba ocupado por el sondeo de fondo (el ciclo de "Datos
        // del sitio" cada ~7.5s puede retenerlo varios segundos él solo).
        // El PIN en sí ya se validó arriba con una sola consulta local -- no
        // hay ninguna razón para que el técnico espere a que el equipo
        // responda solo para entrar a la pantalla. Se dispara en segundo
        // plano (sin esperar la respuesta HTTP) y el tope de 6s queda como
        // red de seguridad para no dejar tareas colgadas indefinidamente, no
        // como algo que el usuario llegue a sentir.
        if (dispositivo is not null)
        {
            _ = IniciarSesionEscrituraEnSegundoPlanoAsync(dispositivo);
        }

        // El token es lo que de verdad abre el panel y las escrituras (ver
        // SesionVerificacion): sin él, entrar directo a /panel o llamar a
        // la API no sirve de nada.
        return Ok(new { token = _sesion.Iniciar() });
    }

    // El panel lo consulta al abrir: 200 si el token de la sesión sigue
    // vigente, 401 si no (nunca validó, salió, se perdió el equipo o se
    // reinició la app).
    [HttpGet("estado")]
    public IActionResult Estado()
    {
        return _sesion.EsValida(Request) ? Ok() : Unauthorized(new { motivo = "sin_sesion" });
    }

    private async Task IniciarSesionEscrituraEnSegundoPlanoAsync(Dispositivo dispositivo)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await _modbusWriter.IniciarSesionEscrituraAsync(dispositivo, cts.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo iniciar la sesión de escritura sostenida para el dispositivo {Nombre}", dispositivo.Nombre);
        }
    }

    // Se llama al volver a la pantalla de inicio (botón "Volver al sitio")
    // -- suelta de verdad el candado que IniciarSesionEscrituraAsync dejó
    // sostenido. Best-effort: si falla, igual queda el respaldo del
    // apagado de la app (ver Program.cs).
    [HttpPost("salir")]
    public async Task<IActionResult> Salir()
    {
        _sesion.Terminar();

        var dispositivo = await _db.Dispositivos.FirstOrDefaultAsync();
        if (dispositivo is not null)
        {
            try
            {
                await _modbusWriter.TerminarSesionEscrituraAsync(dispositivo);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudo terminar la sesión de escritura sostenida para el dispositivo {Nombre}", dispositivo.Nombre);
            }
        }

        return Ok();
    }
}

public record ValidarPinRequest(string Pin);

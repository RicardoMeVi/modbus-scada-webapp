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

    public VerificacionController(AppDbContext db, IModbusWriter modbusWriter, ILogger<VerificacionController> logger)
    {
        _db = db;
        _modbusWriter = modbusWriter;
        _logger = logger;
    }

    // El PIN de este modal es el mismo campo "Contraseña UTD" de "Datos del
    // sitio" (ContrasenaUtd, dirección Modbus 250 -- ver SiteRegisterMap.cs)
    // -- no un valor de configuración aparte. Si el técnico lo cambia desde
    // ahí (se escribe al equipo real y se persiste local), la próxima vez
    // que se abra la app hay que entrar con el valor nuevo. Un sitio recién
    // instalado arranca en Dispositivo.ContrasenaUtdPorDefecto (ver
    // PlaceholderDeviceSeeder).
    [HttpPost("validar")]
    public async Task<IActionResult> Validar([FromBody] ValidarPinRequest request)
    {
        var dispositivo = await _db.Dispositivos.FirstOrDefaultAsync();
        var pinValido = dispositivo?.ContrasenaUtd ?? Dispositivo.ContrasenaUtdPorDefecto;
        if (request.Pin != pinValido)
        {
            return Unauthorized();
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

        return Ok();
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

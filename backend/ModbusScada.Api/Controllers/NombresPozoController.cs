using Microsoft.AspNetCore.Mvc;
using ModbusScada.Api.Data;
using ModbusScada.Api.Models;
using ModbusScada.Api.Services;

namespace ModbusScada.Api.Controllers;

// Ver comentario grande en Models/NombrePozo.cs: nombre "amigable" del
// aprovechamiento, indexado por el NSUT (número de serie de la UTD, no
// por Dispositivo.Id) para que cada pozo tenga el suyo aunque se use la
// misma notebook. Sin escritura Modbus acá -- es metadato puramente local.
[ApiController]
[Route("api/[controller]")]
public class NombresPozoController : ControllerBase
{
    private readonly AppDbContext _db;

    public NombresPozoController(AppDbContext db)
    {
        _db = db;
    }

    // Un NSUT de relleno (vacío, "0000", "N/A"...) no tiene nombre: ver
    // NsutValido. Se trata igual que uno sin nombre guardado.
    [HttpGet("{nsut}")]
    public async Task<ActionResult<NombrePozo>> GetPorNsut(string nsut)
    {
        var llave = NsutValido.Llave(nsut);
        if (llave is null)
        {
            return NotFound();
        }

        var registro = await _db.NombresPozo.FindAsync(llave);
        return registro is null ? NotFound() : registro;
    }

    [HttpPut("{nsut}")]
    [RequiereSesion]
    public async Task<IActionResult> Guardar(string nsut, [FromBody] GuardarNombrePozoRequest request)
    {
        var llave = NsutValido.Llave(nsut);
        if (llave is null || string.IsNullOrWhiteSpace(request.Nombre))
        {
            return BadRequest();
        }

        var registro = await _db.NombresPozo.FindAsync(llave);
        if (registro is null)
        {
            registro = new NombrePozo { Nsut = llave };
            _db.NombresPozo.Add(registro);
        }

        registro.Nombre = request.Nombre.Trim();
        await _db.SaveChangesAsync();
        return NoContent();
    }
}

public record GuardarNombrePozoRequest(string Nombre);

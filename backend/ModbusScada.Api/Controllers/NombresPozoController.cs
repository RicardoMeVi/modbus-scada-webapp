using Microsoft.AspNetCore.Mvc;
using ModbusScada.Api.Data;
using ModbusScada.Api.Models;

namespace ModbusScada.Api.Controllers;

// Ver comentario grande en Models/NombrePozo.cs: nombre "amigable" de un
// pozo, indexado por Nsm (no por Dispositivo.Id) para que viaje con el
// equipo físico en vez de quedar atado a la notebook que lo escribió
// primero. Sin escritura Modbus acá -- es metadato puramente local.
[ApiController]
[Route("api/[controller]")]
public class NombresPozoController : ControllerBase
{
    private readonly AppDbContext _db;

    public NombresPozoController(AppDbContext db)
    {
        _db = db;
    }

    [HttpGet("{nsm}")]
    public async Task<ActionResult<NombrePozo>> GetPorNsm(string nsm)
    {
        var registro = await _db.NombresPozo.FindAsync(nsm);
        return registro is null ? NotFound() : registro;
    }

    [HttpPut("{nsm}")]
    public async Task<IActionResult> Guardar(string nsm, [FromBody] GuardarNombrePozoRequest request)
    {
        if (string.IsNullOrWhiteSpace(nsm) || string.IsNullOrWhiteSpace(request.Nombre))
        {
            return BadRequest();
        }

        var registro = await _db.NombresPozo.FindAsync(nsm);
        if (registro is null)
        {
            registro = new NombrePozo { Nsm = nsm };
            _db.NombresPozo.Add(registro);
        }

        registro.Nombre = request.Nombre;
        await _db.SaveChangesAsync();
        return NoContent();
    }
}

public record GuardarNombrePozoRequest(string Nombre);

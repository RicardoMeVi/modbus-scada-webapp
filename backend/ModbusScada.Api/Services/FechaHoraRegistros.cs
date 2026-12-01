using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Data;
using ModbusScada.Api.Models;

namespace ModbusScada.Api.Services;

// Día=699, Mes=700, Año=701, Hora=702, Minutos=704, Segundos=706 --
// confirmados con hardware real el 2026-10-13: con el entorno de prueba
// limpio (después de un reinicio de la PC -- ver nota sobre el estado del
// puerto COM3 más abajo) se leyó el rango 699-710 dos veces seguidas con
// unos segundos de diferencia: 704 se queda igual (cambia una vez por
// minuto, es Minutos) y 706 avanza rápido entre una lectura y la otra
// (cambia todo el tiempo, es Segundos). El reporte del usuario con fotos de
// la UTD física confirmó el bug exacto que predice esto: con el mapeo
// viejo (Minutos=705, Segundos=704) editar "Minutos" en la app no se veía
// reflejado en ningún lado, y editar "Segundos" aparecía en el campo
// MINUTOS de la pantalla física -- exactamente lo que pasa si 705 es un
// registro sin uso y 704 es el Minutos real.
//
// El comentario viejo de acá abajo (ya no aplica) descartaba este mismo
// mapeo dos veces en 2026-09 diciendo que "la lectura empeora" con
// 704/706 -- no se pudo reproducir esta vez. La hipótesis más probable,
// dado todo lo investigado el 2026-10-13: esas pruebas de 2026-09 corrían
// contra un puerto COM3/adaptador RS-485 con estado acumulado corrupto de
// tantos procesos matados a la fuerza sin soltar el puerto -- un reinicio
// de la PC durante esta sesión hizo que escrituras que antes revertían en
// 1-3 segundos (confirmado con un log de alta resolución) se sostuvieran
// sin revertir. No se puede descartar del todo que vuelva a pasar, pero ya
// no hay evidencia de hardware real en contra de 704/706 específicamente.
public static class FechaHoraRegistros
{
    public static readonly (string Nombre, int Direccion)[] Mapa =
    {
        ("Día", 699),
        ("Mes", 700),
        ("Año", 701),
        ("Hora", 702),
        ("Minutos", 704),
        ("Segundos", 706),
    };

    public static void AsegurarDirecciones(AppDbContext db)
    {
        foreach (var dispositivo in db.Dispositivos.Include(d => d.Registros))
        {
            bool huboCambios = false;

            foreach (var (nombre, direccionCorrecta) in Mapa)
            {
                var registro = dispositivo.Registros.FirstOrDefault(r => r.Nombre == nombre);
                if (registro is null)
                {
                    dispositivo.Registros.Add(new RegistroModbus
                    {
                        Nombre = nombre,
                        Tabla = TipoTablaModbus.HoldingRegister,
                        Direccion = direccionCorrecta,
                        TipoDato = TipoDatoModbus.UInt16
                    });
                    huboCambios = true;
                }
                else if (registro.Direccion != direccionCorrecta)
                {
                    registro.Direccion = direccionCorrecta;
                    huboCambios = true;
                }
            }

            if (huboCambios)
            {
                db.SaveChanges();
            }
        }
    }
}

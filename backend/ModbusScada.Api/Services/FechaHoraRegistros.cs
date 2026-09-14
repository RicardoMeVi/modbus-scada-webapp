using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Data;
using ModbusScada.Api.Models;

namespace ModbusScada.Api.Services;

// Direcciones confirmadas con HARDWARE REAL (el usuario las probó a mano,
// leyendo en vivo y comparando contra la pantalla física de la UTD -- ver
// también CONTEXTONuevo.md/PENDIENTES): Día=699, Mes=700, Año=701,
// Hora=702, Minutos=703, Segundos=704, un bloque consecutivo.
//
// OJO -- intento de corrección descartado: el proyecto Kinco real (pantalla
// "21:Fecha Hora", componentes NI6-NI11) muestra direcciones CRUDAS
// 700/701/702/703/705/707 para Día/Mes/Año/Hora/Minutos/Segundos -- con el
// mismo ajuste -1 que se usa en el resto del mapa de sitio, eso daría
// Minutos=704 y Segundos=706 en vez de 703/704. Se probó ese cambio y el
// usuario confirmó que la lectura empeoró (antes SÍ leía bien) -- así que
// el ajuste -1 uniforme NO aplica igual para estos dos campos en
// particular (a diferencia de Día/Mes/Año/Hora, donde sí coincide). No se
// sabe todavía por qué esos dos widgets del proyecto Kinco no siguen el
// mismo patrón -- se vuelve a lo confirmado con hardware real hasta
// entender esa diferencia.
public static class FechaHoraRegistros
{
    public static readonly (string Nombre, int Direccion)[] Mapa =
    {
        ("Día", 699),
        ("Mes", 700),
        ("Año", 701),
        ("Hora", 702),
        ("Minutos", 703),
        ("Segundos", 704),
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

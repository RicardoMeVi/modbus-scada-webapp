using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Data;
using ModbusScada.Api.Models;

namespace ModbusScada.Api.Services;

// Caudal instantáneo y Totalizado (sección 6 "Medidores" de la
// especificación del Interrogador). El manual trae dos columnas: "Dirección
// Modbus" 9/11, que cuenta desde 1 como ModScan, y "Dirección HMI UTD"
// LW8/LW10, que es el offset real del protocolo. Antes se usaba la columna
// Modbus (9/11, Float32) y el Totalizado siempre salía 0.00.
//
// Confirmado con hardware real el 2026-12-08 (lectura cruda, COM11, esclavo
// 1, función 03): 8=0, 9=0, 10=745, 11=0, 12=0, con la UTD mostrando un
// totalizado de 745 m3. El valor está en 10 como entero (un 745.0 en
// Float32 se vería como 0x443A 0x4000, no como un 745 limpio). Se toma como
// entero de 32 bits con la palabra baja primero (10=baja, 11=alta), que es
// como los HMI Kinco guardan un dato de 32 bits en LW, el mismo orden que
// ya usa la Contraseña UTD (249/250). Pendiente: no se pudo distinguir si la
// palabra alta es la 11 o la 9, porque ambas están en 0. Hace falta un
// totalizado mayor a 65535 para confirmarlo. El Caudal se asume con el
// mismo formato que el Totalizado porque el manual describe los dos igual
// ("32 bits"). Valía 0 durante la prueba, así que su formato no está
// confirmado con hardware.
//
// En ConvertirValor (ModbusPollingService), "DCBA" significa registros[1] =
// palabra alta y registros[0] = palabra baja, que es justo este orden.
//
// Decimales (2026-12-09): el Caudal en la app salía 10 veces mayor que en la
// pantalla de la UTD (UTD 22.22 -> app 222.2, dato de campo del usuario), así
// que la app divide entre 10 (ver RegistroModbus.Decimales). Pendiente
// confirmar con una lectura cruda de 8-9 con flujo distinto de cero. El
// Totalizado no lleva decimales: 745 en el registro = 745 m3 en la UTD.
public static class MedidoresRegistros
{
    public const string Caudal = "Caudal instantáneo";
    public const string Totalizado = "Totalizado";
    public const int DireccionCaudal = 8;
    public const int DireccionTotalizado = 10;
    public const int DecimalesCaudal = 1;
    public const int DecimalesTotalizado = 0;
    public const TipoDatoModbus TipoDato = TipoDatoModbus.UInt32;
    public const string OrdenBytes = "DCBA";

    // Corrige bases ya instaladas (el seeder solo actúa en una base nueva).
    // Solo toca los dos registros de medidores, y solo si difieren.
    public static void AsegurarDirecciones(AppDbContext db)
    {
        (string Nombre, int Direccion, int Decimales)[] mapa =
        {
            (Caudal, DireccionCaudal, DecimalesCaudal),
            (Totalizado, DireccionTotalizado, DecimalesTotalizado),
        };

        foreach (var dispositivo in db.Dispositivos.Include(d => d.Registros))
        {
            bool huboCambios = false;

            foreach (var (nombre, direccion, decimales) in mapa)
            {
                var registro = dispositivo.Registros.FirstOrDefault(r => r.Nombre == nombre);
                if (registro is null) continue;

                if (registro.Direccion != direccion || registro.TipoDato != TipoDato
                    || registro.OrdenBytes != OrdenBytes || (registro.Decimales ?? 0) != decimales)
                {
                    registro.Direccion = direccion;
                    registro.TipoDato = TipoDato;
                    registro.OrdenBytes = OrdenBytes;
                    registro.Decimales = decimales;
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

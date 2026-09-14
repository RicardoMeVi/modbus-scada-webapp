using ModbusScada.Api.Data;
using ModbusScada.Api.Models;

namespace ModbusScada.Api.Services;

// Para el ejecutable de campo (SQLite, hardware real): crea el dispositivo
// con el mismo mapa Modbus real del equipo (UTD ICH PSI), pero sin
// PuertoSerial: se
// arranca sin adivinar un COM que probablemente no exista en la laptop de
// destino (antes decía "COM3" como placeholder, y ModbusPollingService
// insistía con esa dirección concreta en vez de buscar la real). Con
// PuertoSerial vacío, ModbusPollingService.AsegurarPuertoSerialAsync lo
// detecta solo apenas arranca -- no hace falta que nadie entre a
// "Conexión" a mano salvo que la detección automática no encuentre nada.
public static class PlaceholderDeviceSeeder
{
    public static void EnsureDispositivoExiste(AppDbContext db)
    {
        if (db.Dispositivos.Any())
        {
            return;
        }

        db.Dispositivos.Add(new Dispositivo
        {
            Nombre = "UTD ICH PSI",
            // El equipo real (UTD/MOBICON) solo habla Modbus RTU sobre
            // RS-485 -- ver especificación del Interrogador portátil.
            // "COM3" es un placeholder; se corrige al instalar en un sitio
            // real desde la pantalla "Conexión".
            Conexion = TipoConexion.Rtu,
            PuertoSerial = null,
            Puerto = 502,
            SlaveId = 1,
            // PIN inicial del modal "Unidad de Verificación" -- el técnico
            // lo cambia desde "Datos del sitio" (Modbus, dirección 250) una
            // vez instalado, y desde ahí en más hay que entrar con lo que
            // haya quedado configurado.
            ContrasenaUtd = Dispositivo.ContrasenaUtdPorDefecto,
            Registros = new List<RegistroModbus>
            {
                // Caudal instantáneo/Totalizado: direcciones 9/11 según la
                // especificación (sección "Medidores"), no 1/3 como en el
                // simulador original. HoldingRegister es una suposición sin
                // captura de modscan que la respalde (a diferencia de Fecha/
                // hora, Datos del sitio, SMS y FTP, ya confirmados así) --
                // ojo que las notas iniciales del proyecto apuntaban a Input
                // Register para esto, justo lo contrario. A confirmar con
                // hardware real.
                new()
                {
                    Nombre = "Caudal instantáneo",
                    Tabla = TipoTablaModbus.HoldingRegister,
                    Direccion = 9,
                    TipoDato = TipoDatoModbus.Float32,
                    Unidad = "m3/h"
                },
                new()
                {
                    Nombre = "Totalizado",
                    Tabla = TipoTablaModbus.HoldingRegister,
                    Direccion = 11,
                    TipoDato = TipoDatoModbus.Float32,
                    Unidad = "m3"
                },
                // Fecha/Hora (Día/Mes/Año/Hora/Minutos/Segundos) se agrega
                // en FechaHoraRegistros.AsegurarDirecciones, no acá -- esa
                // función también corrige direcciones viejas en bases ya
                // existentes, así que conviene que sea la única fuente.
                new() { Nombre = "Alarmas", Tabla = TipoTablaModbus.HoldingRegister, Direccion = 15, TipoDato = TipoDatoModbus.UInt16 },
                new() { Nombre = "Alarma IHM", Tabla = TipoTablaModbus.HoldingRegister, Direccion = 29, TipoDato = TipoDatoModbus.UInt16 }
            }
        });
        

        db.SaveChanges();
    }
}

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
                // Caudal instantáneo/Totalizado: ver MedidoresRegistros
                // (direcciones LW8/LW10 = 8/10, entero de 32 bits con la
                // palabra baja primero). MedidoresRegistros.AsegurarDirecciones
                // también corrige bases ya instaladas con el mapeo viejo.
                new()
                {
                    Nombre = MedidoresRegistros.Caudal,
                    Tabla = TipoTablaModbus.HoldingRegister,
                    Direccion = MedidoresRegistros.DireccionCaudal,
                    TipoDato = MedidoresRegistros.TipoDato,
                    OrdenBytes = MedidoresRegistros.OrdenBytes,
                    Decimales = MedidoresRegistros.DecimalesCaudal,
                    Unidad = "m3/h"
                },
                new()
                {
                    Nombre = MedidoresRegistros.Totalizado,
                    Tabla = TipoTablaModbus.HoldingRegister,
                    Direccion = MedidoresRegistros.DireccionTotalizado,
                    TipoDato = MedidoresRegistros.TipoDato,
                    OrdenBytes = MedidoresRegistros.OrdenBytes,
                    Decimales = MedidoresRegistros.DecimalesTotalizado,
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

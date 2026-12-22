using System.IO.Ports;

namespace ModbusScada.Api.Services.Modbus;

// Windows no libera un puerto serial en el instante en que se cierra (la
// documentación de SerialPort.Close lo advierte): reabrirlo enseguida
// falla con "acceso denegado" o incluso "el puerto no existe" aunque nadie
// lo tenga. Pasaba siempre al detectar puerto (se cierra el del sondeo y se
// abre al toque para probarlo -> "no encontrado" con la UTD conectada) y al
// reconectar el latido. Unos reintentos cortos lo resuelven; si el puerto
// de verdad está tomado por otro programa, se rinde en ~1s.
public static class AperturaSerial
{
    private const int Intentos = 5;
    private static readonly TimeSpan Pausa = TimeSpan.FromMilliseconds(200);

    public static void AbrirConReintento(SerialPort puerto)
    {
        for (int intento = 1; ; intento++)
        {
            try
            {
                puerto.Open();
                return;
            }
            catch (Exception ex) when (intento < Intentos && ex is UnauthorizedAccessException or IOException)
            {
                Thread.Sleep(Pausa);
            }
        }
    }
}

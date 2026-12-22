using System.IO.Ports;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NModbus;

namespace ModbusScada.Api.Services.Modbus;

public interface IPuertoSerialDetector
{
    IReadOnlyList<string> ListarPuertosDisponibles();

    // `puertoPreferido`: se prueba primero (normalmente el que ya estaba
    // guardado) -- el caso común es que siga siendo el correcto.
    Task<string?> DetectarAsync(byte slaveId, string? puertoPreferido, CancellationToken ct);
}

// Para la config inicial de un sitio real: prueba cada puerto serial con
// una lectura Modbus real (registro 15, "Alarmas") y usa el primero que
// responda, en vez de pedirle al técnico que adivine el COM. Cada intento
// abre su propio SerialPort de corta duración -- no reutiliza el de
// ModbusConnectionFactory. Quien llama tiene que haber cerrado antes la
// conexión del sondeo (y tener tomado el candado del dispositivo): un
// puerto que la propia app tiene abierto no se puede volver a abrir, y la
// detección lo daba por "no encontrado" aunque la UTD estuviera ahí.
public class PuertoSerialDetector : IPuertoSerialDetector
{
    private const int BaudRate = 9600;
    private const int DataBits = 8;
    private const Parity ParidadPuerto = Parity.None;
    private const StopBits BitsDeParada = StopBits.One;
    private const int TimeoutPorPuertoMs = 250;
    private const int RegistroSonda = 15;

    // Tope duro por puerto, por si Open() se traba (lo hace con algunos
    // drivers aunque el timeout de lectura sea corto).
    private static readonly TimeSpan TopePorPuerto = TimeSpan.FromSeconds(2);

    // "COM" + número, sin nada más -- SerialPort.GetPortNames() lee del
    // registro de Windows (HKLM\HARDWARE\DEVICEMAP\SERIALCOMM) y puede
    // devolver entradas huérfanas/corruptas de drivers mal desinstalados
    // (ej. "3COM3" en vez de "COM3"). Se descartan en vez de ofrecérselas
    // al técnico como si fueran puertos reales.
    private static readonly Regex NombrePuertoValido = new(@"^COM\d+$", RegexOptions.IgnoreCase);

    // Sin los puertos Bluetooth (ver PuertosBluetooth): tampoco se ofrecen
    // en la lista manual del modal de Conexión -- si alguien guardaba uno por
    // error, el sondeo y el latido se trababan ~13s cada vez que intentaban
    // abrirlo. Como un puerto guardado que no está en esta lista cuenta como
    // "ausente", el sondeo además se corrige solo (vuelve a detectar).
    public IReadOnlyList<string> ListarPuertosDisponibles()
    {
        var bluetooth = PuertosBluetooth();
        return SerialPort.GetPortNames()
            .Where(p => NombrePuertoValido.IsMatch(p) && !bluetooth.Contains(p))
            .Distinct()
            .OrderBy(p => int.Parse(p[3..]))
            .ToList();
    }

    public async Task<string?> DetectarAsync(byte slaveId, string? puertoPreferido, CancellationToken ct)
    {
        var candidatos = ListarPuertosDisponibles()
            .OrderBy(p => string.Equals(p, puertoPreferido, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();

        foreach (var nombrePuerto in candidatos)
        {
            ct.ThrowIfCancellationRequested();

            // Open() y la lectura en un hilo aparte con tope de tiempo: si el
            // driver se traba, se abandona ese puerto y se sigue con el resto.
            var intento = Task.Run(() => ProbarPuerto(nombrePuerto, slaveId));
            try
            {
                if (await intento.WaitAsync(TopePorPuerto, ct))
                {
                    return nombrePuerto;
                }
            }
            catch (TimeoutException)
            {
                // Trabado -- se sigue con el siguiente.
            }
        }

        return null;
    }

    private static bool ProbarPuerto(string nombrePuerto, byte slaveId)
    {
        SerialPort? puerto = null;
        try
        {
            puerto = new SerialPort(nombrePuerto, BaudRate, ParidadPuerto, DataBits, BitsDeParada)
            {
                ReadTimeout = TimeoutPorPuertoMs,
                WriteTimeout = TimeoutPorPuertoMs
            };
            AperturaSerial.AbrirConReintento(puerto);

            var modbusFactory = new ModbusFactory();
            var transporte = modbusFactory.CreateRtuTransport(new SerialPortStreamAdapter(puerto));
            // Sin reintentos: con los 3 por defecto de NModbus, cada puerto
            // sin la UTD tardaba ~2s en descartarse en vez de 250 ms.
            transporte.Retries = 0;
            var master = modbusFactory.CreateMaster(transporte);
            master.ReadHoldingRegisters(slaveId, RegistroSonda, 1);
            return true;
        }
        catch
        {
            // Puerto ocupado, nada conectado, o no es el UTD.
            return false;
        }
        finally
        {
            try
            {
                puerto?.Close();
            }
            catch
            {
                // Best-effort.
            }

            puerto?.Dispose();
        }
    }

    // Puertos COM virtuales de Bluetooth ("Serie estándar sobre el vínculo
    // Bluetooth"): Windows los registra como \Device\BthModemN en
    // SERIALCOMM. Nunca son la UTD (va por un adaptador USB-RS485) y abrir
    // algunos se traba ~13s (confirmado en la notebook de campo: COM3 y
    // COM16) -- con 4 de ellos la detección tardaba 28s y la pantalla se
    // rendía a los 20s con error. Si no se puede leer el registro, no se
    // excluye nada (mejor lento que no encontrar el puerto).
    private static HashSet<string> PuertosBluetooth()
    {
        var resultado = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows())
        {
            return resultado;
        }

        try
        {
            using var clave = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (clave is null)
            {
                return resultado;
            }

            foreach (var dispositivo in clave.GetValueNames())
            {
                if (dispositivo.Contains("BthModem", StringComparison.OrdinalIgnoreCase)
                    && clave.GetValue(dispositivo) is string puerto)
                {
                    resultado.Add(puerto);
                }
            }
        }
        catch
        {
            // Sin permisos o sin la clave: no se excluye nada.
        }

        return resultado;
    }
}

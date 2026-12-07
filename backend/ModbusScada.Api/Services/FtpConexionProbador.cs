using System.Net.Sockets;
using System.Text;

namespace ModbusScada.Api.Services;

public record ResultadoProbarFtp(bool Ok, string Mensaje);

public interface IFtpConexionProbador
{
    Task<ResultadoProbarFtp> ProbarAsync(string ipServidor, string usuario, string contrasena, CancellationToken ct);
}

// Prueba de conectividad FTP independiente del UTD -- el envío real de
// reportes lo hace el propio equipo por su módem celular (ver tarjetas
// GSM/GPRS en FichaFtp.jsx), nunca pasa por este backend, y el UTD no
// tiene ningún registro Modbus que reporte si ese envío llegó o no. Por
// eso esto NO confirma que un envío real desde el UTD vaya a funcionar --
// solo descarta errores de tecleo en IP/usuario/contraseña, conectándose
// por separado desde donde corra este backend. Como normalmente la
// notebook no tiene salida a internet en campo (ahí solo el UTD la tiene,
// vía su SIM), esto es una herramienta de oficina/diagnóstico, no algo
// que vaya a funcionar durante una visita a un pozo sin señal propia.
//
// Deliberadamente solo hace login (USER/PASS), sin entrar a la carpeta ni
// subir nada: el servidor es de CONAGUA, no nuestro, y sin saber bien cómo
// reacciona a una escritura de prueba no tiene sentido arriesgarse a
// tocar su almacenamiento solo para un diagnóstico.
public class FtpConexionProbador : IFtpConexionProbador
{
    private const int PuertoFtp = 21;
    private static readonly TimeSpan TiempoLimite = TimeSpan.FromSeconds(6);

    public async Task<ResultadoProbarFtp> ProbarAsync(string ipServidor, string usuario, string contrasena, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TiempoLimite);

        try
        {
            using var cliente = new TcpClient();
            await cliente.ConnectAsync(ipServidor, PuertoFtp, cts.Token);
            await using var stream = cliente.GetStream();
            using var lector = new StreamReader(stream, Encoding.ASCII);
            await using var escritor = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };

            var bienvenida = await LeerRespuestaAsync(lector, cts.Token);
            if (!bienvenida.StartsWith("220", StringComparison.Ordinal))
            {
                return new ResultadoProbarFtp(false, $"El servidor no respondió como un FTP válido ({bienvenida}).");
            }

            await escritor.WriteLineAsync($"USER {usuario}");
            var respuestaUsuario = await LeerRespuestaAsync(lector, cts.Token);
            if (respuestaUsuario.StartsWith("230", StringComparison.Ordinal))
            {
                // Algunos servidores aceptan el login solo con el usuario.
                return new ResultadoProbarFtp(true, "Conexión y usuario correctos.");
            }
            if (!respuestaUsuario.StartsWith("331", StringComparison.Ordinal))
            {
                return new ResultadoProbarFtp(false, $"El servidor rechazó el usuario ({respuestaUsuario}).");
            }

            await escritor.WriteLineAsync($"PASS {contrasena}");
            var respuestaContrasena = await LeerRespuestaAsync(lector, cts.Token);
            if (respuestaContrasena.StartsWith("230", StringComparison.Ordinal))
            {
                return new ResultadoProbarFtp(true, "Conexión, usuario y contraseña correctos.");
            }

            return new ResultadoProbarFtp(false, $"Usuario o contraseña incorrectos ({respuestaContrasena}).");
        }
        catch (OperationCanceledException)
        {
            return new ResultadoProbarFtp(false, "No se pudo contactar al servidor (tiempo de espera agotado).");
        }
        catch (SocketException ex)
        {
            return new ResultadoProbarFtp(false, $"No se pudo contactar al servidor ({ex.SocketErrorCode}).");
        }
        catch (Exception)
        {
            // Cubre casos como IP/usuario vacíos (ArgumentException de
            // TcpClient) -- el formulario ya no deja mandar la prueba sin
            // esos campos, pero esto evita un 500 crudo si llegara a pasar.
            return new ResultadoProbarFtp(false, "No se pudo completar la prueba: revisa los datos ingresados.");
        }
    }

    // Una respuesta FTP puede venir en varias líneas (multilínea, con "-"
    // después del código en todas menos la última) -- nos quedamos con la
    // última, que es la que trae el código final de 3 dígitos.
    private static async Task<string> LeerRespuestaAsync(StreamReader lector, CancellationToken ct)
    {
        string? linea;
        string ultima = string.Empty;
        while ((linea = await lector.ReadLineAsync(ct)) != null)
        {
            ultima = linea;
            if (linea.Length < 4 || linea[3] != '-')
            {
                break;
            }
        }
        return ultima;
    }
}

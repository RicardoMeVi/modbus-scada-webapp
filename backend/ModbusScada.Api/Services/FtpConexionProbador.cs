using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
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
//
// FTP plano y FTPS explícito (AUTH TLS, puerto 21 -- no FTPS implícito,
// puerto 990) en una sola prueba: no sabíamos de antemano cuál de los dos
// usa el servidor de CONAGUA, así que en vez de elegir uno se intenta
// subir a TLS con "AUTH TLS" apenas llega el saludo. Si el servidor lo
// entiende (234) seguimos USER/PASS cifrados; si no lo soporta responde
// con un error (502/500, comando no reconocido) sin cerrar la conexión y
// seguimos exactamente igual que antes, en texto plano, sobre el mismo
// socket -- ningún servidor FTP real se rompe por recibir un AUTH TLS que
// no entiende, es el mismo mecanismo que usan clientes como FileZilla
// para auto-detectar. El certificado del servidor NO se valida (callback
// que siempre acepta) a propósito: esto es un diagnóstico de
// conectividad/credenciales, no un canal que vaya a mover datos reales
// (el envío real lo hace el UTD por su propio módem, nunca por acá), y
// servidores gubernamentales viejos suelen traer certificados
// autofirmados -- exigir una cadena de confianza acá rompería la prueba
// para un caso legítimo sin ganar nada real a cambio.
public class FtpConexionProbador : IFtpConexionProbador
{
    private const int PuertoFtp = 21;
    private static readonly TimeSpan TiempoLimite = TimeSpan.FromSeconds(6);

    public async Task<ResultadoProbarFtp> ProbarAsync(string ipServidor, string usuario, string contrasena, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TiempoLimite);

        SslStream? capaTls = null;
        try
        {
            using var cliente = new TcpClient();
            await cliente.ConnectAsync(ipServidor, PuertoFtp, cts.Token);
            var streamBase = cliente.GetStream();
            var lector = new StreamReader(streamBase, Encoding.ASCII);
            var escritor = new StreamWriter(streamBase, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };

            var bienvenida = await LeerRespuestaAsync(lector, cts.Token);
            if (!bienvenida.StartsWith("220", StringComparison.Ordinal))
            {
                return new ResultadoProbarFtp(false, $"El servidor no respondió como un FTP válido ({bienvenida}).");
            }

            var usoTls = false;
            await escritor.WriteLineAsync("AUTH TLS");
            var respuestaAuth = await LeerRespuestaAsync(lector, cts.Token);
            if (respuestaAuth.StartsWith("234", StringComparison.Ordinal))
            {
                capaTls = new SslStream(streamBase, leaveInnerStreamOpen: true, (_, _, _, _) => true);
                await capaTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = ipServidor }, cts.Token);
                lector = new StreamReader(capaTls, Encoding.ASCII);
                escritor = new StreamWriter(capaTls, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
                usoTls = true;
            }
            // Si no empezó con 234 (típicamente 500/502), el servidor no
            // soporta/ofrece FTPS explícito -- seguimos sobre streamBase,
            // en texto plano, con la misma conexión ya abierta.

            var sufijo = usoTls ? " (FTPS)" : " (FTP)";

            await escritor.WriteLineAsync($"USER {usuario}");
            var respuestaUsuario = await LeerRespuestaAsync(lector, cts.Token);
            if (respuestaUsuario.StartsWith("230", StringComparison.Ordinal))
            {
                // Algunos servidores aceptan el login solo con el usuario.
                return new ResultadoProbarFtp(true, $"Conexión y usuario correctos{sufijo}.");
            }
            if (!respuestaUsuario.StartsWith("331", StringComparison.Ordinal))
            {
                return new ResultadoProbarFtp(false, $"El servidor rechazó el usuario ({respuestaUsuario}).");
            }

            await escritor.WriteLineAsync($"PASS {contrasena}");
            var respuestaContrasena = await LeerRespuestaAsync(lector, cts.Token);
            if (respuestaContrasena.StartsWith("230", StringComparison.Ordinal))
            {
                return new ResultadoProbarFtp(true, $"Conexión, usuario y contraseña correctos{sufijo}.");
            }

            return new ResultadoProbarFtp(false, $"Usuario o contraseña incorrectos ({respuestaContrasena}).");
        }
        catch (OperationCanceledException)
        {
            return new ResultadoProbarFtp(false, "No se pudo contactar al servidor (tiempo de espera agotado).");
        }
        catch (AuthenticationException ex)
        {
            return new ResultadoProbarFtp(false, $"El servidor ofreció FTPS pero falló la negociación TLS ({ex.Message}).");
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
        finally
        {
            capaTls?.Dispose();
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

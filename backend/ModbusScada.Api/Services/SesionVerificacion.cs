using System.Security.Cryptography;
using System.Text;

namespace ModbusScada.Api.Services;

// Sesión de configuración abierta al validar la contraseña de la UTD (ver
// VerificacionController). Antes el PIN solo lo pedía la pantalla: con la
// dirección del backend (http://127.0.0.1:5136) cualquiera podía abrir
// /panel directo en un navegador, o llamar a la API, y configurar el
// equipo sin contraseña. Ahora el backend entrega un token al validar y
// las escrituras lo exigen (ver RequiereSesionAttribute).
//
// Una sola sesión a la vez (una notebook, un equipo): validar de nuevo
// reemplaza el token anterior. Vive solo en memoria, así que reiniciar la
// app la cierra, igual que ContrasenaUtd se olvida al arrancar.
public class SesionVerificacion
{
    public const string Encabezado = "X-Sesion-Utd";

    private readonly object _sync = new();
    private byte[]? _token;

    public string Iniciar()
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        lock (_sync)
        {
            _token = Encoding.ASCII.GetBytes(token);
        }
        return token;
    }

    public void Terminar()
    {
        lock (_sync)
        {
            _token = null;
        }
    }

    public bool EsValida(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        lock (_sync)
        {
            return _token is not null
                && CryptographicOperations.FixedTimeEquals(_token, Encoding.ASCII.GetBytes(token));
        }
    }

    public bool EsValida(HttpRequest request) => EsValida(request.Headers[Encabezado].ToString());
}

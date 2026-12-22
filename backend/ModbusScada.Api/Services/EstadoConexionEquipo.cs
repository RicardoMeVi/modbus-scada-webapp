using Microsoft.AspNetCore.SignalR;
using ModbusScada.Api.Hubs;

namespace ModbusScada.Api.Services;

// Estado "equipo conectado / desconectado" por dispositivo, calculado en el
// backend y empujado a la pantalla por SignalR ("estadoEquipo"). Antes la
// pantalla lo deducía sola esperando ~7s sin lecturas; ahora lo alimentan
// dos fuentes y se avisa en el momento del cambio:
//   - MonitorConexionEquipoService: latido de 1 registro cada 500 ms, y
//     chequeo de que el puerto COM siga existiendo (adaptador USB quitado).
//   - ModbusPollingService: el resultado de cada ciclo normal de sondeo.
// Un fallo aislado no alcanza: hacen falta FallasParaDesconectar seguidos
// (un glitch suelto del bus RS-485 no debe sacar al técnico del panel).
// Que el puerto COM desaparezca sí desconecta de inmediato: no hay duda.
public class EstadoConexionEquipo
{
    public const int FallasParaDesconectar = 2;

    private readonly IHubContext<ModbusHub> _hub;
    private readonly ILogger<EstadoConexionEquipo> _logger;
    private readonly SesionVerificacion _sesion;
    private readonly object _sync = new();
    private readonly Dictionary<int, (bool Conectado, int Fallas)> _estado = new();

    public EstadoConexionEquipo(IHubContext<ModbusHub> hub, ILogger<EstadoConexionEquipo> logger, SesionVerificacion sesion)
    {
        _hub = hub;
        _sesion = sesion;
        _logger = logger;
    }

    // null = todavía sin dato (ej. recién arrancó el backend).
    public bool? EstaConectado(int dispositivoId)
    {
        lock (_sync)
        {
            return _estado.TryGetValue(dispositivoId, out var e) ? e.Conectado : null;
        }
    }

    public void ReportarExito(int dispositivoId) => Actualizar(dispositivoId, d => (true, 0), "respondió");

    public void ReportarFalla(int dispositivoId) =>
        Actualizar(dispositivoId, d => (d.Conectado && d.Fallas + 1 < FallasParaDesconectar, d.Fallas + 1), "sin respuesta");

    public void ReportarPuertoAusente(int dispositivoId) =>
        Actualizar(dispositivoId, d => (false, FallasParaDesconectar), "puerto COM ausente (adaptador desconectado)");

    // Para los clientes que se conectan después de un cambio (ej. al pasar
    // de la pantalla de inicio al panel, que abre su propia conexión): se
    // reenvía el estado completo periódicamente, no solo en las transiciones.
    public Task PublicarTodosAsync(CancellationToken ct)
    {
        List<(int Id, bool Conectado)> copia;
        lock (_sync)
        {
            copia = _estado.Select(e => (e.Key, e.Value.Conectado)).ToList();
        }

        return Task.WhenAll(copia.Select(e => PublicarAsync(e.Id, e.Conectado, ct)));
    }

    private void Actualizar(int dispositivoId, Func<(bool Conectado, int Fallas), (bool Conectado, int Fallas)> cambio, string motivo)
    {
        bool cambioDeEstado;
        bool conectadoAhora;
        lock (_sync)
        {
            var antes = _estado.TryGetValue(dispositivoId, out var e) ? e : (Conectado: false, Fallas: FallasParaDesconectar);
            var despues = cambio(antes);
            _estado[dispositivoId] = despues;
            conectadoAhora = despues.Conectado;
            cambioDeEstado = despues.Conectado != antes.Conectado;
        }

        if (cambioDeEstado)
        {
            _logger.LogInformation("Equipo {Dispositivo}: {Estado} ({Motivo}).",
                dispositivoId, conectadoAhora ? "CONECTADO" : "DESCONECTADO", motivo);
            // Sin equipo se cierra la sesión de configuración: la UTD que se
            // conecte después puede ser otro pozo y tiene que pedir su PIN.
            if (!conectadoAhora)
            {
                _sesion.Terminar();
            }

            _ = PublicarAsync(dispositivoId, conectadoAhora, CancellationToken.None);
        }
    }

    private async Task PublicarAsync(int dispositivoId, bool conectado, CancellationToken ct)
    {
        try
        {
            await _hub.Clients.All.SendAsync("estadoEquipo", new { DispositivoId = dispositivoId, Conectado = conectado }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No se pudo publicar estadoEquipo de {Dispositivo}.", dispositivoId);
        }
    }
}

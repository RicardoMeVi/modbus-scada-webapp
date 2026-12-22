using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Data;
using ModbusScada.Api.Models;
using ModbusScada.Api.Services.Modbus;

namespace ModbusScada.Api.Services;

// Detecta en ~1-2s que se perdió el equipo, sin esperar al sondeo normal
// (cada 2.5s, ver ModbusPollingService). Dos casos, porque se ven distinto
// desde la notebook:
//   1. Se quita el adaptador USB: Windows saca el puerto COM de la lista al
//      instante -> desconectado en el siguiente tick (<500 ms).
//   2. Se cae el cable RS-485 del lado de la UTD (el adaptador sigue
//      puesto): el COM sigue existiendo y RS-485 no tiene ninguna señal de
//      "cable presente" -- la única forma de saberlo es que la UTD deje de
//      contestar. Por eso el latido: leer 1 registro cada 500 ms (a 9600
//      baudios son ~20 ms de bus, no estorba al resto).
// Solo RTU: es el único transporte que se usa en campo.
public class MonitorConexionEquipoService : BackgroundService
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromMilliseconds(500);

    // Si el bus está ocupado (sondeo normal o un guardado en curso), no se
    // espera: se salta este latido. Ese sondeo/guardado ya reporta solo si
    // falla (ModbusPollingService), así que no se pierde la detección.
    private static readonly TimeSpan EsperaMaximaCandado = TimeSpan.FromMilliseconds(100);

    // Timeout corto y sin reintentos para el latido: la UTD contesta 1
    // registro en decenas de ms. Con los 3 reintentos por defecto de
    // NModbus, un latido sin respuesta tardaría ~4s en fallar.
    private const int TimeoutLatidoMs = 600;

    private static readonly TimeSpan IntervaloRepublicar = TimeSpan.FromSeconds(2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IModbusConnectionFactory _connectionFactory;
    private readonly IPuertoSerialDetector _puertoDetector;
    private readonly EstadoConexionEquipo _estado;
    private readonly ILogger<MonitorConexionEquipoService> _logger;

    public MonitorConexionEquipoService(
        IServiceScopeFactory scopeFactory,
        IModbusConnectionFactory connectionFactory,
        IPuertoSerialDetector puertoDetector,
        EstadoConexionEquipo estado,
        ILogger<MonitorConexionEquipoService> logger)
    {
        _scopeFactory = scopeFactory;
        _connectionFactory = connectionFactory;
        _puertoDetector = puertoDetector;
        _estado = estado;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var ultimaPublicacion = DateTime.UtcNow;
        using var timer = new PeriodicTimer(Intervalo);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                // Se relee en cada tick (consulta mínima a SQLite local): con
                // la lista cacheada unos segundos, después de guardar otro
                // puerto el latido seguía abriendo el VIEJO, que quedaba
                // tomado y la detección no lo podía probar.
                List<Dispositivo> dispositivos;
                using (var scope = _scopeFactory.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    dispositivos = await db.Dispositivos.AsNoTracking()
                        .Where(d => d.Conexion == TipoConexion.Rtu)
                        .ToListAsync(stoppingToken);
                }

                // Misma lista que usa el resto de la app (sin Bluetooth): un
                // puerto guardado que no está acá cuenta como ausente y no se
                // intenta abrir.
                var puertosPresentes = _puertoDetector.ListarPuertosDisponibles().ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var dispositivo in dispositivos)
                {
                    await RevisarAsync(dispositivo, puertosPresentes, stoppingToken);
                }

                if (DateTime.UtcNow - ultimaPublicacion > IntervaloRepublicar)
                {
                    await _estado.PublicarTodosAsync(stoppingToken);
                    ultimaPublicacion = DateTime.UtcNow;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Monitor de conexión: error en el ciclo, se reintenta en el próximo.");
            }
        }
    }

    private async Task RevisarAsync(Dispositivo dispositivo, HashSet<string> puertosPresentes, CancellationToken stoppingToken)
    {
        if (string.IsNullOrEmpty(dispositivo.PuertoSerial))
        {
            return; // todavía sin emparejar (lo resuelve el enlace automático del sondeo)
        }

        // Caso 1: adaptador USB quitado. No hace falta tocar el bus.
        if (!puertosPresentes.Contains(dispositivo.PuertoSerial))
        {
            _estado.ReportarPuertoAusente(dispositivo.Id);
            return;
        }

        IDisposable candado;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
        {
            cts.CancelAfter(EsperaMaximaCandado);
            try
            {
                candado = await _connectionFactory.BloquearAsync(dispositivo.Id, cts.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                return; // bus ocupado -- ver EsperaMaximaCandado
            }
        }

        using (candado)
        {
            // Caso 2: latido. Cualquier registro sirve; el 26 (control de
            // escritura) ya se lee en cada ciclo del sondeo, es inofensivo.
            try
            {
                var master = _connectionFactory.ObtenerMasterRtu(dispositivo);
                var transporte = master.Transport;
                var (reintentosAntes, timeoutAntes) = (transporte.Retries, transporte.ReadTimeout);
                transporte.Retries = 0;
                transporte.ReadTimeout = TimeoutLatidoMs;
                try
                {
                    await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroControlEscritura, 1);
                }
                finally
                {
                    transporte.Retries = reintentosAntes;
                    transporte.ReadTimeout = timeoutAntes;
                }

                _estado.ReportarExito(dispositivo.Id);
            }
            catch (Exception ex)
            {
                _estado.ReportarFalla(dispositivo.Id);
                _logger.LogDebug(ex, "Latido sin respuesta de {Nombre}.", dispositivo.Nombre);

                // Un timeout es "la UTD no contestó" (cable): el puerto está
                // bien, se sigue usando. Cualquier otro error (ej. el
                // adaptador se quitó y se volvió a poner) deja el SerialPort
                // inservible: se cierra para que el próximo intento lo abra
                // de nuevo.
                if (ex is not TimeoutException)
                {
                    _connectionFactory.CerrarConexionRtu(dispositivo.PuertoSerial!);
                }
            }
        }
    }
}

using System.Net.Sockets;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Data;
using ModbusScada.Api.Hubs;
using ModbusScada.Api.Models;
using ModbusScada.Api.Services.Modbus;
using NModbus;

namespace ModbusScada.Api.Services;

// Lee periódicamente los dispositivos Modbus (TCP o RTU) configurados en la
// base de datos (tabla Dispositivos/RegistrosModbus) y publica cada lectura
// a los clientes conectados vía SignalR, además de persistirla como
// histórico.
public class ModbusPollingService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<ModbusHub> _hubContext;
    private readonly ILogger<ModbusPollingService> _logger;
    private readonly IModbusConnectionFactory _connectionFactory;
    private readonly IPuertoSerialDetector _puertoDetector;
    private readonly ModbusFactory _modbusFactory = new();
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2.5);

    // Antes en 6 (15s): un cambio hecho directo en la UTD física (no desde
    // la app) tardaba hasta 15s en reflejarse acá, encima del refresco del
    // frontend (ver REFRESCO_MS en useDispositivos.js). En 3 queda en 7.5s
    // -- la mitad, sin acercarse a cada ciclo (1), que le daría demasiado
    // uso al bus RS-485 compartido (un solo maestro) a costa de las
    // lecturas en vivo, que comparten la misma conexión serial.
    private const int CiclosPorLecturaDeSitio = 3;
    private const int CiclosPorSincronizarReloj = 60;
    private int _ciclo;

    public ModbusPollingService(
        IServiceScopeFactory scopeFactory,
        IHubContext<ModbusHub> hubContext,
        ILogger<ModbusPollingService> logger,
        IModbusConnectionFactory connectionFactory,
        IPuertoSerialDetector puertoDetector)
    {
        _scopeFactory = scopeFactory;
        _hubContext = hubContext;
        _logger = logger;
        _connectionFactory = connectionFactory;
        _puertoDetector = puertoDetector;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);

        while (!stoppingToken.IsCancellationRequested &&
               await timer.WaitForNextTickAsync(stoppingToken))
        {
            await PollAllDevicesAsync(stoppingToken);
        }
    }

    private async Task PollAllDevicesAsync(CancellationToken stoppingToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var dispositivos = await db.Dispositivos
            .Include(d => d.Registros)
            .ToListAsync(stoppingToken);

        bool leerConfigSitio = _ciclo % CiclosPorLecturaDeSitio == 0;
        bool sincronizarReloj = _ciclo % CiclosPorSincronizarReloj == 0;
        _ciclo++;

        foreach (var dispositivo in dispositivos)
        {
            try
            {
                await PollDeviceAsync(db, dispositivo, leerConfigSitio, sincronizarReloj, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Fallo al leer dispositivo {Nombre} ({Ip}:{Puerto})",
                    dispositivo.Nombre, dispositivo.IpAddress, dispositivo.Puerto);
            }
        }
    }

    private async Task PollDeviceAsync(AppDbContext db, Dispositivo dispositivo, bool leerConfigSitio, bool sincronizarReloj, CancellationToken stoppingToken)
    {
        if (dispositivo.Conexion == TipoConexion.Rtu)
        {
            await PollDeviceRtuAsync(db, dispositivo, leerConfigSitio, sincronizarReloj, stoppingToken);
            return;
        }

        using var tcpClient = new TcpClient();
        await tcpClient.ConnectAsync(dispositivo.IpAddress!, dispositivo.Puerto, stoppingToken);
        using IModbusMaster master = _modbusFactory.CreateMaster(tcpClient);

        // Ver comentario en IModbusConnectionFactory.BloquearAsync: sin
        // esto, una escritura que llega por HTTP mientras este ciclo está
        // a mitad de leer podría entrelazarse en el mismo socket/puerto.
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, stoppingToken);
        await LeerYPublicarRegistrosAsync(db, dispositivo, master, leerConfigSitio, sincronizarReloj, stoppingToken);
    }

    // A diferencia de TCP (conexión nueva y descartable por ciclo), el
    // master RTU es persistente -- lo entrega ModbusConnectionFactory, que
    // reutiliza el mismo SerialPort entre ciclos. Si algo falla durante la
    // lectura, se cierra la conexión para que el próximo ciclo la reabra
    // desde cero en vez de insistir con un puerto en mal estado.
    private async Task PollDeviceRtuAsync(AppDbContext db, Dispositivo dispositivo, bool leerConfigSitio, bool sincronizarReloj, CancellationToken stoppingToken)
    {
        if (!await AsegurarPuertoSerialAsync(db, dispositivo, stoppingToken))
        {
            return; // todavía sin puerto -- se vuelve a intentar el próximo ciclo
        }

        var master = _connectionFactory.ObtenerMasterRtu(dispositivo);

        try
        {
            using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, stoppingToken);
            await LeerYPublicarRegistrosAsync(db, dispositivo, master, leerConfigSitio, sincronizarReloj, stoppingToken);
        }
        catch
        {
            _connectionFactory.CerrarConexionRtu(dispositivo.PuertoSerial!);
            throw;
        }
    }

    // Enlace automático: si el dispositivo RTU todavía no tiene PuertoSerial
    // configurado (instalación recién hecha, ver PlaceholderDeviceSeeder),
    // se prueba encontrarlo solo -- mismo método que el botón "Detectar
    // automáticamente" de la pantalla Conexión (ver PuertoSerialDetector),
    // pero corriendo cada ciclo sin que nadie lo dispare a mano. Sin esto,
    // un sitio recién instalado se queda sin ninguna lectura hasta que un
    // técnico entra al Panel -- que a su vez requiere señal real para
    // pasar el loader de la pantalla de inicio (ver PantallaSitio.jsx) --
    // y ahí adentro va manualmente a "Conexión" a hacer exactamente esto.
    // Se persiste apenas se encuentra, así que los ciclos siguientes
    // conectan directo sin volver a probar puerto por puerto.
    private async Task<bool> AsegurarPuertoSerialAsync(AppDbContext db, Dispositivo dispositivo, CancellationToken stoppingToken)
    {
        if (!string.IsNullOrEmpty(dispositivo.PuertoSerial))
        {
            return true;
        }

        var encontrado = await _puertoDetector.DetectarAsync(dispositivo.SlaveId, stoppingToken);
        if (encontrado is null)
        {
            _logger.LogDebug("Enlace automático: todavía no se encontró ningún puerto que responda para {Nombre}.", dispositivo.Nombre);
            return false;
        }

        dispositivo.PuertoSerial = encontrado;
        await db.SaveChangesAsync(stoppingToken);
        _logger.LogInformation("Enlace automático: {Nombre} quedó pareado con {Puerto} sin intervención manual.", dispositivo.Nombre, encontrado);
        return true;
    }

    // Nombre -> cómo convertir DateTime.Now a lo que espera ese registro
    // (ver FechaHoraRegistros.Mapa para las direcciones reales, confirmadas
    // con hardware real: Día=699, Mes=700, Año=701, Hora=702,
    // Minutos=703, Segundos=704).
    private static readonly Dictionary<string, Func<DateTime, ushort>> CamposReloj = new()
    {
        ["Día"] = ahora => (ushort)ahora.Day,
        ["Mes"] = ahora => (ushort)ahora.Month,
        ["Año"] = ahora => (ushort)ahora.Year,
        ["Hora"] = ahora => (ushort)ahora.Hour,
        ["Minutos"] = ahora => (ushort)ahora.Minute,
        ["Segundos"] = ahora => (ushort)ahora.Second,
    };

    // Rango plausible por nombre de registro -- ver comentario donde se usa
    // (LeerYPublicarRegistrosAsync). Año va hasta 2099 nomás porque un
    // registro de 16 bits corrupto puede devolver cualquier cosa hasta
    // 65535; cualquier año fuera de este rango es obviamente un glitch, no
    // un valor real de la UTD.
    private static readonly Dictionary<string, (double Min, double Max)> RangosPlausibles = new()
    {
        ["Día"] = (1, 31),
        ["Mes"] = (1, 12),
        ["Año"] = (2000, 2099),
        ["Hora"] = (0, 23),
        ["Minutos"] = (0, 59),
        ["Segundos"] = (0, 59),
    };

    // Escribe la hora actual en los registros de Fecha/Hora del dispositivo
    // -- ver comentario de CiclosPorSincronizarReloj. Best-effort por campo,
    // igual que el resto de las escrituras de config: si el dispositivo no
    // tiene alguno de estos registros (ej. el simulador mock), simplemente
    // no hay nada que escribir para ese nombre. Envuelve el lote en el
    // modo edición de Fecha/Hora (registro 716) una sola vez para los 6
    // campos, igual que el flujo real "Modificar" -> editar -> "Guardar".
    //
    // OJO: hoy esto no cambia nada contra la UTD real -- el PLC pisa esos
    // registros con su reloj cada ciclo (ver comentario en
    // SiteConfigModbusIO.EntrarModoEdicionFechaHoraAsync). Queda listo
    // para cuando en la UTD saquen esa condición.
    private async Task SincronizarRelojAsync(IModbusMaster master, Dispositivo dispositivo)
    {
        var ahora = DateTime.Now;
        var camposAEscribir = dispositivo.Registros
            .Where(r => CamposReloj.ContainsKey(r.Nombre) && r.Tabla == TipoTablaModbus.HoldingRegister)
            .ToList();

        if (camposAEscribir.Count == 0)
        {
            return;
        }

        await SiteConfigModbusIO.EntrarModoEdicionFechaHoraAsync(master, dispositivo, _logger);

        foreach (var registro in camposAEscribir)
        {
            var obtenerValor = CamposReloj[registro.Nombre];
            try
            {
                await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)registro.Direccion, obtenerValor(ahora));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudo sincronizar '{Campo}' (dirección {Direccion}) del dispositivo {Nombre}",
                    registro.Nombre, registro.Direccion, dispositivo.Nombre);
            }
        }

        await SiteConfigModbusIO.SalirModoEdicionFechaHoraAsync(master, dispositivo, _logger);
    }

    private async Task LeerYPublicarRegistrosAsync(
        AppDbContext db, Dispositivo dispositivo, IModbusMaster master, bool leerConfigSitio, bool sincronizarReloj, CancellationToken stoppingToken)
    {
        if (sincronizarReloj)
        {
            // Antes de leer, para que la lectura de este mismo ciclo (más
            // abajo) ya publique la hora recién sincronizada por SignalR,
            // en vez de esperar al próximo ciclo.
            await SincronizarRelojAsync(master, dispositivo);
        }

        if (leerConfigSitio)
        {
            // Actualiza las columnas fijas (Rfc, Nsm, SmsNumero, etc.) desde
            // el equipo real -- sin esto, esos campos solo reflejarían lo
            // último que alguien guardó desde la app, nunca lo que el
            // equipo realmente tiene. Best-effort por campo (ver
            // SiteConfigModbusIO), no aborta el resto del ciclo si falla.
            // Solo se marca como "fresca" (ConfiguracionSitioLeidaEn) si al
            // menos un campo se leyó y validó de verdad -- el front usa esa
            // marca para no mostrar como si fuera actual algo que en
            // realidad quedó guardado de una sesión vieja.
            if (await SiteConfigModbusIO.LeerCamposAsync(master, dispositivo, _logger))
            {
                dispositivo.ConfiguracionSitioLeidaEn = DateTime.UtcNow;
            }
        }

        // ContrasenaUtd queda afuera de LeerCamposAsync (ver
        // ExcluirDeSondeoPasivo) porque también es el PIN de acceso a la
        // app -- esta función aparte sí la revisa, con doble confirmación
        // antes de aceptar un cambio (ver comentario en SiteConfigModbusIO).
        // A diferencia del resto de "config de sitio" (leerConfigSitio,
        // ~30s), esto corre **cada ciclo** (~5s) -- es una sola lectura de
        // un registro, no satura el bus, y hace que la doble confirmación
        // tarde ~10s en vez de hasta 60s+ (que se sentía como que algo
        // andaba mal, aunque funcionaba).
        await SiteConfigModbusIO.VerificarCambioDeContrasenaAsync(master, dispositivo, _logger);

        foreach (var registro in dispositivo.Registros)
        {
            double valor = await LeerRegistroAsync(master, dispositivo.SlaveId, registro);

            // A diferencia de los campos de texto (SiteConfigModbusIO ya
            // valida formato/imprimibilidad), los registros numéricos como
            // Fecha/Hora no tenían ningún chequeo -- un glitch de un solo
            // registro (bit flip en RS-485) se aceptaba y publicaba igual.
            // Caso real: Año leyendo 2075 mientras Día/Mes/Hora/Min/Seg
            // daban valores plausibles -- el resto del mensaje llegó bien,
            // solo ese registro se corrompió. Mejor no publicar esta
            // lectura puntual (se reintenta el próximo ciclo, 5s después)
            // que mostrar una fecha imposible.
            if (RangosPlausibles.TryGetValue(registro.Nombre, out var rango) && (valor < rango.Min || valor > rango.Max))
            {
                _logger.LogWarning(
                    "Lectura descartada: '{Campo}' = {Valor} fuera de rango plausible ({Min}-{Max}), posible glitch de comunicación.",
                    registro.Nombre, valor, rango.Min, rango.Max);
                continue;
            }

            db.LecturasHistoricas.Add(new LecturaHistorica
            {
                RegistroModbusId = registro.Id,
                Valor = valor,
                Timestamp = DateTime.UtcNow
            });

            await _hubContext.Clients
                .All
                .SendAsync("lectura", new
                {
                    dispositivo.Id,
                    RegistroId = registro.Id,
                    registro.Nombre,
                    Valor = valor,
                    Timestamp = DateTime.UtcNow
                }, stoppingToken);
        }

        await db.SaveChangesAsync(stoppingToken);
    }

    private static async Task<double> LeerRegistroAsync(IModbusMaster master, byte slaveId, RegistroModbus registro)
    {
        ushort numRegistros = registro.TipoDato is TipoDatoModbus.UInt32 or TipoDatoModbus.Int32 or TipoDatoModbus.Float32
            ? (ushort)2
            : (ushort)1;

        ushort[] crudos = registro.Tabla switch
        {
            TipoTablaModbus.HoldingRegister => await master.ReadHoldingRegistersAsync(slaveId, (ushort)registro.Direccion, numRegistros),
            TipoTablaModbus.InputRegister => await master.ReadInputRegistersAsync(slaveId, (ushort)registro.Direccion, numRegistros),
            TipoTablaModbus.Coil => new[] { (await master.ReadCoilsAsync(slaveId, (ushort)registro.Direccion, 1))[0] ? (ushort)1 : (ushort)0 },
            TipoTablaModbus.DiscreteInput => new[] { (await master.ReadInputsAsync(slaveId, (ushort)registro.Direccion, 1))[0] ? (ushort)1 : (ushort)0 },
            _ => throw new NotSupportedException($"Tabla Modbus no soportada: {registro.Tabla}")
        };

        return ConvertirValor(crudos, registro.TipoDato, registro.OrdenBytes);
    }

    // Combina 1-2 registros de 16 bits según el tipo de dato y el orden de
    // bytes del fabricante (ABCD por defecto). Ver sección 4.4 de CONTEXTO.md.
    private static double ConvertirValor(ushort[] registros, TipoDatoModbus tipoDato, string? ordenBytes)
    {
        if (registros.Length == 1)
        {
            return tipoDato == TipoDatoModbus.Int16 ? (short)registros[0] : registros[0];
        }

        var (hi, lo) = (ordenBytes ?? "ABCD").ToUpperInvariant() switch
        {
            "DCBA" => (registros[1], registros[0]),
            _ => (registros[0], registros[1]) // ABCD (estándar)
        };

        uint combinado = ((uint)hi << 16) | lo;

        return tipoDato switch
        {
            TipoDatoModbus.Int32 => (int)combinado,
            TipoDatoModbus.Float32 => BitConverter.Int32BitsToSingle((int)combinado),
            _ => combinado // UInt32
        };
    }
}

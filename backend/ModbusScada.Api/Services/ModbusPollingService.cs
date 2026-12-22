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
    private readonly EstadoConexionEquipo _estadoConexion;
    private readonly ModbusFactory _modbusFactory = new();
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2.5);

    // Ya no es el mecanismo principal para detectar un cambio hecho directo
    // en el panel físico de la UTD -- ese trabajo lo hace ahora el watch del
    // registro de control (ver DetectarControlExternoAsync más abajo),
    // mucho más rápido (un ciclo, ~2.5s) y sin sondear los ~16 campos a
    // ciegas. Este intervalo queda como red de respaldo nomás, bien
    // espaciado, por si ese watch se perdiera alguna transición (ej. la app
    // estuvo cerrada un instante justo en el momento exacto del cambio).
    private const int CiclosPorLecturaDeSitio = 30;

    private int _ciclo;

    // Último valor observado del registro de control de escritura (26) por
    // dispositivo, y si en ese momento YA sabíamos que había alguien con
    // control (nuestra propia sesión de "Unidad de Verificación", ver
    // SiteConfigModbusIO.HaySesionActiva) -- para distinguir "está en 1
    // porque somos nosotros" de "está en 1 porque alguien activó el menú
    // físico de la UTD". Ver DetectarControlExternoAsync.
    private readonly Dictionary<int, bool> _controlExternoActivo = new();

    // Nudge de arranque para Fecha/Hora: "Escoger" (registro 715, ver
    // SiteRegisterMap.RegistroEscogerFechaHora) controla hacia dónde copia
    // la macro fecha_hora.c de la UTD -- en 1 copia el reloj real HACIA
    // 699-706 cada ciclo (lo que lee esta app); en 0 es al revés. Si la UTD
    // arranca/reinicia con Escoger en 0 (sin nada en el proyecto que lo
    // inicialice en 1 -- confirmado 2026-12-15 con el macro corregido,
    // ver el comentario grande en VerificarCambioDeContrasenaAsync para el
    // patrón equivalente con el PIN) 699-706 quedan congelados en lo que
    // sea que haya ahí (típicamente 0 de fábrica) hasta que alguien entre a
    // "Modificar"/"Guardar" en Fecha/Hora -- SalirModoEdicionFechaHoraAsync
    // es el único lugar que pone Escoger=1 hoy. Eso explica el reporte de
    // campo: Fecha/Hora no se leía al conectar, solo después de escribir y
    // guardar una vez. Se escribe acá, una sola vez por dispositivo por
    // corrida del backend (y solo si tuvo éxito -- si falla se reintenta el
    // próximo ciclo), ANTES de la primera lectura de registros, para que
    // 699-706 empiecen a refrescarse solos sin depender de una edición
    // manual. Seguro de escribir sin coordinarse con una edición en curso:
    // es la primera lectura de este dispositivo en esta corrida del
    // backend, así que todavía no pudo haber ninguna sesión de
    // "Modificar" abierta desde la app (nadie vio datos todavía para
    // decidir editar algo).
    private readonly HashSet<int> _escogerFechaHoraInicializado = new();

    public ModbusPollingService(
        IServiceScopeFactory scopeFactory,
        IHubContext<ModbusHub> hubContext,
        ILogger<ModbusPollingService> logger,
        IModbusConnectionFactory connectionFactory,
        IPuertoSerialDetector puertoDetector,
        EstadoConexionEquipo estadoConexion)
    {
        _scopeFactory = scopeFactory;
        _hubContext = hubContext;
        _logger = logger;
        _connectionFactory = connectionFactory;
        _puertoDetector = puertoDetector;
        _estadoConexion = estadoConexion;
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
        _ciclo++;

        foreach (var dispositivo in dispositivos)
        {
            try
            {
                await PollDeviceAsync(db, dispositivo, leerConfigSitio, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Fallo al leer dispositivo {Nombre} ({Ip}:{Puerto})",
                    dispositivo.Nombre, dispositivo.IpAddress, dispositivo.Puerto);
            }
        }
    }

    private async Task PollDeviceAsync(AppDbContext db, Dispositivo dispositivo, bool leerConfigSitio, CancellationToken stoppingToken)
    {
        if (dispositivo.Conexion == TipoConexion.Rtu)
        {
            await PollDeviceRtuAsync(db, dispositivo, leerConfigSitio, stoppingToken);
            return;
        }

        using var tcpClient = new TcpClient();
        await tcpClient.ConnectAsync(dispositivo.IpAddress!, dispositivo.Puerto, stoppingToken);
        using IModbusMaster master = _modbusFactory.CreateMaster(tcpClient);

        // Ver comentario en IModbusConnectionFactory.BloquearAsync: sin
        // esto, una escritura que llega por HTTP mientras este ciclo está
        // a mitad de leer podría entrelazarse en el mismo socket/puerto.
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, stoppingToken);
        await LeerYPublicarRegistrosAsync(db, dispositivo, master, leerConfigSitio, stoppingToken);
    }

    // A diferencia de TCP (conexión nueva y descartable por ciclo), el
    // master RTU es persistente -- lo entrega ModbusConnectionFactory, que
    // reutiliza el mismo SerialPort entre ciclos. Si algo falla durante la
    // lectura, se cierra la conexión para que el próximo ciclo la reabra
    // desde cero en vez de insistir con un puerto en mal estado.
    private async Task PollDeviceRtuAsync(AppDbContext db, Dispositivo dispositivo, bool leerConfigSitio, CancellationToken stoppingToken)
    {
        if (!await AsegurarPuertoSerialAsync(db, dispositivo, stoppingToken))
        {
            return; // todavía sin puerto -- se vuelve a intentar el próximo ciclo
        }

        try
        {
            using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, stoppingToken);
            // Adentro del candado: pedido antes, este ciclo podía quedarse
            // esperando con un master que la detección de puerto cerró
            // mientras tanto (o abrir el COM justo mientras la detección
            // intentaba probarlo), y fallaba un ciclo de más al reconectar.
            var master = _connectionFactory.ObtenerMasterRtu(dispositivo);
            await LeerYPublicarRegistrosAsync(db, dispositivo, master, leerConfigSitio, stoppingToken);
            _estadoConexion.ReportarExito(dispositivo.Id);
        }
        catch
        {
            // Mientras este ciclo tiene el bus, el latido de
            // MonitorConexionEquipoService se salta -- por eso este ciclo
            // también cuenta para detectar la desconexión.
            _estadoConexion.ReportarFalla(dispositivo.Id);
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
    //
    // También cuando el puerto guardado ya no existe: si el técnico conecta
    // el adaptador en otra entrada USB, Windows le asigna otro COM (ej.
    // COM11 -> COM12) y antes la app se quedaba insistiendo con el viejo
    // para siempre, hasta que alguien entrara a "Conexión" a detectarlo.
    // Ahora se vuelve a buscar sola (rápido: sin los puertos Bluetooth, ver
    // PuertoSerialDetector).
    private async Task<bool> AsegurarPuertoSerialAsync(AppDbContext db, Dispositivo dispositivo, CancellationToken stoppingToken)
    {
        var puertoGuardado = dispositivo.PuertoSerial;
        if (!string.IsNullOrEmpty(puertoGuardado)
            && _puertoDetector.ListarPuertosDisponibles().Contains(puertoGuardado, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        string? encontrado;
        using (await _connectionFactory.BloquearAsync(dispositivo.Id, stoppingToken))
        {
            _connectionFactory.CerrarTodasLasConexionesRtu(); // ver CerrarTodasLasConexionesRtu
            encontrado = await _puertoDetector.DetectarAsync(dispositivo.SlaveId, puertoGuardado, stoppingToken);
        }

        if (encontrado is null)
        {
            _logger.LogDebug("Enlace automático: todavía no se encontró ningún puerto que responda para {Nombre}.", dispositivo.Nombre);
            return false;
        }

        dispositivo.PuertoSerial = encontrado;
        await db.SaveChangesAsync(stoppingToken);
        _logger.LogInformation("Enlace automático: {Nombre} quedó pareado con {Puerto} (antes: {Anterior}) sin intervención manual.",
            dispositivo.Nombre, encontrado, puertoGuardado ?? "ninguno");
        return true;
    }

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

    // Lee el registro de control de escritura (26) para detectar si alguien
    // activó el menú físico de "Unidad de Verificación" de la UTD mientras
    // nosotros no teníamos ninguna sesión propia abierta (HaySesionActiva).
    // Como esto corre adentro del mismo candado por dispositivo que
    // serializa cualquier escritura nuestra (BloquearAsync en
    // PollDeviceRtuAsync/PollDeviceAsync), nunca puede "pescar" una de
    // nuestras propias escrituras puntuales a mitad de camino -- para
    // cuando este chequeo corre, esa escritura ya soltó el control del
    // todo, o hay una sesión sostenida (que HaySesionActiva sí ve), o es
    // genuinamente externo.
    //
    // Devuelve true justo en el ciclo en que ese control externo se SUELTA
    // (26 vuelve a 0) -- ese es el momento de forzar una relectura completa
    // de "Datos del sitio", por si cambiaron algo mientras lo tenían
    // tomado. Best-effort: una falla acá no debe tumbar el resto del ciclo,
    // simplemente no detecta nada esta vez y se reintenta el próximo.
    private async Task<bool> DetectarControlExternoLiberadoAsync(IModbusMaster master, Dispositivo dispositivo)
    {
        try
        {
            var leido = await master.ReadHoldingRegistersAsync(
                dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroControlEscritura, 1);
            bool controlExternoAhora = leido[0] != 0 && !SiteConfigModbusIO.HaySesionActiva(dispositivo.Id);

            _controlExternoActivo.TryGetValue(dispositivo.Id, out var estabaActivo);
            _controlExternoActivo[dispositivo.Id] = controlExternoAhora;

            return estabaActivo && !controlExternoAhora;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "No se pudo leer el registro de control de escritura para detectar actividad externa en {Nombre}.",
                dispositivo.Nombre);
            return false;
        }
    }

    private async Task LeerYPublicarRegistrosAsync(
        AppDbContext db, Dispositivo dispositivo, IModbusMaster master, bool leerConfigSitio, CancellationToken stoppingToken)
    {
        // Va primero a propósito (antes de leerConfigSitio/contraseña, más
        // abajo): a diferencia de esos dos, este foreach NO atrapa el error
        // de cada registro por separado, así que si el equipo está
        // desconectado de verdad, el primer registro tira y corta acá mismo
        // -- en ~1 intento, no 16+. Puesto después, un ciclo con el equipo
        // desconectado se quedaba agotando el timeout de cada uno de los
        // ~16 campos de "Datos del sitio" (best-effort, no cortan solos)
        // antes de llegar a este foreach y recién ahí fallar -- varios
        // segundos reteniendo el candado compartido (BloquearAsync) por
        // nada, hambreando otros pedidos que lo necesitan (ej. validar PIN,
        // que también lo toma para la sesión de escritura -- confirmado con
        // hardware real: con el equipo desconectado, validar PIN quedaba
        // esperando más de 60s detrás de estos ciclos).
        // Sin reintentos en todo el ciclo: si el equipo no contesta, cada
        // lectura falla en ~1s (un timeout) en vez de ~4s (los 3 reintentos
        // por defecto de NModbus). Mientras este ciclo tiene el bus, el
        // latido (MonitorConexionEquipoService) no puede entrar -- con
        // reintentos, desconectar el cable justo durante la relectura de
        // "Datos del sitio" (~16 campos) lo dejaba ocupado ~60s y la app
        // tardaba eso en darse cuenta. Un glitch suelto solo pierde esa
        // lectura; el siguiente ciclo llega 2.5s después.
        var reintentosAntes = master.Transport.Retries;
        master.Transport.Retries = 0;
        try
        {
            await LeerYPublicarRegistrosPrincipalesAsync(db, dispositivo, master, stoppingToken);
            await LeerRestoDelCicloAsync(db, dispositivo, master, leerConfigSitio, stoppingToken);
        }
        finally
        {
            master.Transport.Retries = reintentosAntes;
        }
    }

    private async Task LeerYPublicarRegistrosPrincipalesAsync(
        AppDbContext db, Dispositivo dispositivo, IModbusMaster master, CancellationToken stoppingToken)
    {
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
    }

    private async Task LeerRestoDelCicloAsync(
        AppDbContext db, Dispositivo dispositivo, IModbusMaster master, bool leerConfigSitio, CancellationToken stoppingToken)
    {
        // Ver el comentario grande junto a _escogerFechaHoraInicializado
        // más arriba. Va DESPUÉS del foreach de arriba a propósito -- ahí ya
        // sabemos que el equipo responde de verdad (si estuviera
        // desconectado, el foreach ya cortó la ejecución más arriba), así
        // que esta escritura de más no le suma un timeout completo al caso
        // "equipo desconectado". Esta misma lectura/ciclo todavía va a
        // mostrar 699-706 con lo que haya quedado (potencialmente viejo) --
        // recién el próximo ciclo de la macro de la UTD (hasta 1s después)
        // los refresca de verdad, pero ya sin depender de que alguien edite
        // y guarde Fecha/Hora primero.
        if (!_escogerFechaHoraInicializado.Contains(dispositivo.Id))
        {
            try
            {
                await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)SiteRegisterMap.RegistroEscogerFechaHora, 1);
                _escogerFechaHoraInicializado.Add(dispositivo.Id);
                _logger.LogInformation(
                    "Escoger (Fecha/Hora, registro {Direccion}) inicializado en 1 para {Nombre} -- primer ciclo de esta corrida.",
                    SiteRegisterMap.RegistroEscogerFechaHora, dispositivo.Nombre);
            }
            catch (Exception ex)
            {
                // Best-effort: si falla, se reintenta el próximo ciclo (no
                // se agrega a _escogerFechaHoraInicializado).
                _logger.LogDebug(ex,
                    "No se pudo inicializar Escoger en 1 para {Nombre}, se reintenta el próximo ciclo.", dispositivo.Nombre);
            }
        }

        // Lectura rápida y barata (un solo registro) para detectar si
        // alguien tomó el control de escritura desde el menú físico de la
        // UTD mientras nosotros no tenemos ninguna sesión propia abierta --
        // ver DetectarControlExternoAsync. Si la respuesta es que justo
        // ahora lo soltaron, fuerza una relectura completa de "Datos del
        // sitio" en ESTE mismo ciclo, sin esperar al próximo barrido
        // periódico (CiclosPorLecturaDeSitio, que quedó como red de
        // respaldo bien espaciada).
        if (await DetectarControlExternoLiberadoAsync(master, dispositivo))
        {
            leerConfigSitio = true;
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

        var valor = ConvertirValor(crudos, registro.TipoDato, registro.OrdenBytes);

        // Ver RegistroModbus.Decimales: el equipo guarda un entero y la
        // pantalla de la UTD le pone el punto decimal (Caudal 2234 -> 22.34).
        return registro.Decimales is > 0 ? valor / Math.Pow(10, registro.Decimales.Value) : valor;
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

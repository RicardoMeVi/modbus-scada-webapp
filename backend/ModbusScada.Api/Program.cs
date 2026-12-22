using System.Text.Json.Serialization;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Data;
using ModbusScada.Api.Hubs;
using ModbusScada.Api.Services;
using ModbusScada.Api.Services.Modbus;

// ContentRootPath explícito: por defecto ASP.NET Core usa el directorio de
// trabajo del proceso, no la carpeta del propio ejecutable. Al hacer doble
// clic desde el Explorador ambos coinciden "por accidente", pero un proceso
// lanzado por Tauri (sidecar) puede heredar otro directorio de trabajo, lo
// que rompería la ubicación de wwwroot/appsettings.Campo.json. Inocuo para
// Render/Docker, donde ya coinciden.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

const string FrontendCorsPolicy = "FrontendCors";

// Add services to the container.
builder.Services.AddControllers()
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Único despliegue vigente: el ejecutable de campo (sin nube). Persistencia
// siempre en un archivo SQLite junto al propio ejecutable -- la ruta se
// construye en código (no desde appsettings.Campo.json) para no depender
// del directorio de trabajo del proceso, igual que el ContentRootPath de
// arriba.
builder.Services.AddDbContext<AppDbContext>(options =>
{
    var dbPath = Path.Combine(AppContext.BaseDirectory, "modbus_scada.db");
    options.UseSqlite($"Data Source={dbPath}");
});

builder.Services.AddSignalR();

builder.Services.AddSingleton<IPuertoSerialDetector, PuertoSerialDetector>();
builder.Services.AddHostedService<HistorialPurgaService>();

builder.Services.AddSingleton<IModbusConnectionFactory, ModbusConnectionFactory>();
builder.Services.AddHostedService<ModbusPollingService>();
// Detección rápida de "se perdió el equipo" (latido + puerto COM presente),
// empujada a la pantalla por SignalR -- ver EstadoConexionEquipo.
builder.Services.AddSingleton<SesionVerificacion>();
builder.Services.AddSingleton<EstadoConexionEquipo>();
builder.Services.AddHostedService<MonitorConexionEquipoService>();
builder.Services.AddSingleton<IModbusWriter, RealModbusWriter>();
builder.Services.AddSingleton<ISiteConfigWriter, RealSiteConfigWriter>();

builder.Services.AddCors(options =>
{
    options.AddPolicy(FrontendCorsPolicy, policy =>
    {
        policy.WithOrigins(builder.Configuration.GetSection("FrontendOrigins").Get<string[]>()
                            ?? new[] { "http://localhost:5173" })
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

var app = builder.Build();

// Sin migraciones: SQLite es el único proveedor y EnsureCreated alcanza
// para un archivo local de un solo sitio; si el esquema cambia en el
// futuro, un modbus_scada.db ya desplegado en campo no se actualiza solo.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
    // EnsureCreated no hace nada si el archivo ya existía (no compara el
    // modelo actual contra el esquema real) -- así que un modbus_scada.db
    // de una instalación anterior nunca gana columnas nuevas solo, y
    // cualquier query que las use tira "no such column" y tumba el
    // BackgroundService entero (pasó con ConfiguracionSitioLeidaEn). Esto
    // agrega, best-effort, las columnas nullable que falten -- no es un
    // reemplazo de migraciones reales (no maneja renombres/tipos/drops),
    // solo cubre el caso común de sumar un campo opcional nuevo.
    AgregarColumnasFaltantes(db);
    CrearTablasFaltantes(db);
    PlaceholderDeviceSeeder.EnsureDispositivoExiste(db);
    FechaHoraRegistros.AsegurarDirecciones(db);
    MedidoresRegistros.AsegurarDirecciones(db);
    OlvidarContrasenaUtdAlArrancar(db);
}

// La misma notebook de campo configura pozos distintos en visitas
// distintas (ver comentario grande en VerificacionController) -- un
// ContrasenaUtd que sobrevive al cierre de la app es el PIN de OTRO pozo
// la siguiente vez que se abre contra un equipo distinto. Se borra acá, en
// cada arranque, para que el PIN de acceso siempre salga de una lectura
// real y reciente del equipo que esté conectado AHORA (ver
// SiteConfigModbusIO.VerificarCambioDeContrasenaAsync, que la repuebla
// solo una vez que el sondeo de fondo confirma el valor real dos ciclos
// seguidos) en vez de un valor que quedó guardado de la vez anterior.
void OlvidarContrasenaUtdAlArrancar(AppDbContext db)
{
    db.Database.ExecuteSqlRaw("UPDATE \"Dispositivos\" SET \"ContrasenaUtd\" = NULL");
}

// Ver comentario arriba: EnsureCreated no actualiza el esquema de un
// modbus_scada.db que ya existía. Esta lista es el único lugar a tocar
// cuando se agregue una columna nullable nueva a Dispositivo/RegistroModbus
// -- un cambio de tipo, un rename o un drop necesitan más que esto (en ese
// caso sí hace falta una migración real).
void AgregarColumnasFaltantes(AppDbContext db)
{
    (string Tabla, string Columna, string TipoSql)[] columnasEsperadas =
    [
        ("Dispositivos", "ConfiguracionSitioLeidaEn", "TEXT"),
        ("RegistrosModbus", "Decimales", "INTEGER"),
    ];

    var conexion = db.Database.GetDbConnection();
    conexion.Open();

    foreach (var (tabla, columna, tipoSql) in columnasEsperadas)
    {
        using var comandoInfo = conexion.CreateCommand();
        comandoInfo.CommandText = $"PRAGMA table_info(\"{tabla}\")";
        using var lector = comandoInfo.ExecuteReader();

        bool existe = false;
        while (lector.Read())
        {
            if (string.Equals(lector.GetString(1), columna, StringComparison.OrdinalIgnoreCase))
            {
                existe = true;
                break;
            }
        }
        lector.Close();

        if (!existe)
        {
            using var comandoAlter = conexion.CreateCommand();
            comandoAlter.CommandText = $"ALTER TABLE \"{tabla}\" ADD COLUMN \"{columna}\" {tipoSql} NULL";
            comandoAlter.ExecuteNonQuery();
        }
    }
}

// Mismo problema que AgregarColumnasFaltantes de arriba, pero para una
// tabla nueva entera (NombresPozo) en vez de una columna: EnsureCreated no
// la crea en un modbus_scada.db que ya existía de una instalación anterior.
// "CREATE TABLE IF NOT EXISTS" cubre tanto el caso de un .db viejo como el
// de uno nuevo (donde EnsureCreated ya la creó, y esto no hace nada).
void CrearTablasFaltantes(AppDbContext db)
{
    var conexion = db.Database.GetDbConnection();
    // AgregarColumnasFaltantes (arriba) ya deja esta misma conexión
    // abierta -- Open() de nuevo sobre una conexión ya abierta tira.
    if (conexion.State != System.Data.ConnectionState.Open)
    {
        conexion.Open();
    }

    // La primera versión de esta tabla usaba la Unidad de Verificación como
    // llave (solo duró un día de pruebas); se cambió a NSUT. Si quedó esa
    // versión, se descarta para crearla con la columna correcta.
    using (var comandoInfo = conexion.CreateCommand())
    {
        comandoInfo.CommandText = "SELECT COUNT(*) FROM pragma_table_info('NombresAprovechamiento') WHERE name = 'UnidadVerificacion'";
        if (Convert.ToInt64(comandoInfo.ExecuteScalar()) > 0)
        {
            using var comandoDrop = conexion.CreateCommand();
            comandoDrop.CommandText = "DROP TABLE \"NombresAprovechamiento\"";
            comandoDrop.ExecuteNonQuery();
        }
    }

    using var comando = conexion.CreateCommand();
    comando.CommandText =
        "CREATE TABLE IF NOT EXISTS \"NombresAprovechamiento\" (\"Nsut\" TEXT NOT NULL CONSTRAINT \"PK_NombresAprovechamiento\" PRIMARY KEY, \"Nombre\" TEXT NOT NULL)";
    comando.ExecuteNonQuery();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Campo"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// El ejecutable de campo embebe el build de React en wwwroot y lo sirve
// desde el mismo proceso. Inocuo en Render/Docker (ahí no existe wwwroot).
//
// Todo archivo SIN hash de contenido en el nombre (index.html, icons.svg,
// favicon.svg -- cualquier cosa fuera de /assets/) nunca debe cachearse:
// solo los archivos de /assets/ que genera Vite llevan un hash que cambia
// solo si el contenido cambia, así que esos sí son seguros de cachear para
// siempre. El WebView2 que usa Tauri mantiene una caché en disco que
// sobrevive entre una ejecución de la app y la siguiente (no es como
// refrescar una pestaña) -- sin este header, después de generar una
// versión nueva del .exe la ventana puede seguir mostrando cualquiera de
// estos archivos sin hash tal como estaban en una ejecución anterior,
// aunque los archivos en disco ya estén actualizados (esto pasó de verdad
// con icons.svg: index.html apuntaba bien al bundle nuevo, pero el ícono
// nuevo agregado a icons.svg no aparecía porque ese archivo específico
// seguía cacheado).
void NoCachearSinHash(StaticFileResponseContext ctx)
{
    if (!ctx.Context.Request.Path.StartsWithSegments("/assets"))
    {
        ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
    }
}

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = NoCachearSinHash });

// Sin certificado TLS en el sidecar local -- forzar HTTPS rompería todas
// las llamadas.
if (!app.Environment.IsEnvironment("Campo"))
{
    app.UseHttpsRedirection();
}

app.UseCors(FrontendCorsPolicy);

app.UseAuthorization();

// Señal de que el proceso ya levantó y la base de datos responde -- lo que
// el sidecar de Tauri consulta para saber cuándo mostrar la app real.
app.MapGet("/health", async (AppDbContext db) =>
    await db.Database.CanConnectAsync() ? Results.Ok(new { status = "ok" }) : Results.StatusCode(503));

app.MapControllers();

// Identidad del backend: el arranque de la app (frontend/src-tauri/src/lib.rs)
// y la pantalla de error-arranque.html lo consultan para confirmar que lo que
// responde en el puerto es ESTE backend y no otro programa que lo tenga
// ocupado. Abierto a cualquier origen a propósito: la pantalla de error se
// sirve desde Tauri (otro origen) y no devuelve nada sensible.
app.MapGet("/api/salud", (HttpContext contexto) =>
{
    contexto.Response.Headers.AccessControlAllowOrigin = "*";
    return Results.Ok(new { app = "interrogador-portatil" });
});
app.MapHub<ModbusHub>("/hubs/modbus");
app.MapFallbackToFile("index.html", new StaticFileOptions { OnPrepareResponse = NoCachearSinHash });

// Respaldo de la sesión de escritura sostenida (ver VerificacionController
// y SiteConfigModbusIO.IniciarSesionEscrituraAsync): si la app se cierra
// con el candado del registro 26 todavía tomado (el técnico nunca volvió a
// la pantalla de inicio -- cerró la ventana directo desde el Panel), esto
// intenta soltarlo antes de que el proceso termine. Best-effort con
// timeout corto -- ApplicationStopping no espera para siempre, y si el
// equipo no responde no hay mucho más que hacer.
app.Lifetime.ApplicationStopping.Register(() =>
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var modbusWriter = scope.ServiceProvider.GetRequiredService<IModbusWriter>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var dispositivos = db.Dispositivos.ToList();
        foreach (var dispositivo in dispositivos)
        {
            modbusWriter.TerminarSesionEscrituraAsync(dispositivo, cts.Token).GetAwaiter().GetResult();
        }
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "No se pudo soltar el candado de escritura sostenido al apagar la app.");
    }

    // A pedido: que la app funcione más parecido a la UTD física vieja --
    // se conecta, lee, se edita, se desconecta, y no queda nada guardado de
    // una sesión a la otra. Un valor cacheado (sobre todo ContrasenaUtd) que
    // sobrevive entre aperturas de la app puede quedar desactualizado si se
    // cambió algo directo en el panel físico de la UTD mientras la app
    // estaba cerrada -- eso fue justo la causa de un PIN correcto que la
    // app rechazaba como "incorrecto".
    //
    // Deliberadamente NO se borra todo el dispositivo: PuertoSerial (y el
    // resto de la config de conexión: Conexion/IpAddress/Puerto/SlaveId)
    // se mantiene para no perder la detección automática ya hecha -- sin
    // esto, cada apertura tendría que volver a escanear puertos desde cero.
    // Tampoco se borra la fila en sí (Id/Nombre), solo se vacían los campos
    // que el equipo real tiene que volver a confirmar frescos. El
    // historial de lecturas se borra entero -- a pedido, "Exportar
    // reporte" ya no tiene que funcionar sin el equipo conectado.
    try
    {
        foreach (var dispositivo in db.Dispositivos)
        {
            dispositivo.Nsm = null;
            dispositivo.Nsue = null;
            dispositivo.Nsut = null;
            dispositivo.Rfc = null;
            dispositivo.UnidadVerificacion = null;
            dispositivo.ContrasenaUtd = null;
            dispositivo.Latitud = null;
            dispositivo.Longitud = null;
            dispositivo.SmsNumero = null;
            dispositivo.SmsHoraEnvio = null;
            dispositivo.SmsMinutoEnvio = null;
            dispositivo.SmsTipoMensaje = null;
            dispositivo.FtpIpServidor = null;
            dispositivo.FtpUsuario = null;
            dispositivo.FtpContrasena = null;
            dispositivo.FtpCarpeta = null;
            dispositivo.FtpHoraEnvio = null;
            dispositivo.FtpMinutoEnvio = null;
            dispositivo.FtpTipoMensaje = null;
            dispositivo.ConfiguracionSitioLeidaEn = null;
        }

        db.LecturasHistoricas.RemoveRange(db.LecturasHistoricas);
        db.SaveChanges();
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "No se pudo limpiar la configuración de sitio/historial al apagar la app.");
    }
});

app.Run();

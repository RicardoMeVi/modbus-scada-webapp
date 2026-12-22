using Microsoft.EntityFrameworkCore;
using ModbusScada.Api.Models;

namespace ModbusScada.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<Dispositivo> Dispositivos => Set<Dispositivo>();
    public DbSet<RegistroModbus> RegistrosModbus => Set<RegistroModbus>();
    public DbSet<LecturaHistorica> LecturasHistoricas => Set<LecturaHistorica>();
    public DbSet<NombrePozo> NombresPozo => Set<NombrePozo>();

    // Toda fecha se guarda en UTC (DateTime.UtcNow), pero SQLite no guarda
    // la zona: al leerla volvía "sin zona" y se mandaba al frontend sin la
    // "Z" final, así que el navegador la tomaba como hora local. En el
    // reporte salían las lecturas 6 horas adelantadas (18:34 en vez de
    // 12:34). Se marca como UTC al leer para que salga con su "Z".
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<FechaUtcConverter>();
    }

    private sealed class FechaUtcConverter : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>
    {
        public FechaUtcConverter()
            : base(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
        {
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Dispositivo>()
            .HasMany(d => d.Registros)
            .WithOne(r => r.Dispositivo)
            .HasForeignKey(r => r.DispositivoId);

        modelBuilder.Entity<RegistroModbus>()
            .HasMany<LecturaHistorica>()
            .WithOne(l => l.RegistroModbus)
            .HasForeignKey(l => l.RegistroModbusId);

        // Tabla nueva al pasar de NSM a NSUT como llave:
        // la vieja "NombresPozo" (por NSM) queda sin uso en las bases que ya
        // la tenían.
        modelBuilder.Entity<NombrePozo>().ToTable("NombresAprovechamiento").HasKey(n => n.Nsut);
    }
}

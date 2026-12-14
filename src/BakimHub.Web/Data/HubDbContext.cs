using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Data;

public class HubDbContext(DbContextOptions<HubDbContext> options)
    : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext
{
    public DbSet<HubApplication> Applications => Set<HubApplication>();
    public DbSet<UserAppMapping> UserAppMappings => Set<UserAppMapping>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<FiixConnection> FiixConnections => Set<FiixConnection>();
    public DbSet<HavaKacakAyari> HavaKacakAyarlari => Set<HavaKacakAyari>();
    public DbSet<HavaKacakBildirimi> HavaKacakBildirimleri => Set<HavaKacakBildirimi>();

    /// <summary>Data Protection anahtarları veritabanında tutulur (sunucu değişse de şifreler çözülebilir).</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<HubApplication>(e =>
        {
            e.ToTable("Applications");
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.IntegrationType).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.OpenMode).HasConversion<string>().HasMaxLength(20);
            e.Ignore(x => x.RequiresCredentials);
        });

        b.Entity<UserAppMapping>(e =>
        {
            e.ToTable("UserAppMappings");
            e.HasIndex(x => new { x.UserId, x.ApplicationId }).IsUnique();
            e.HasOne(x => x.User).WithMany(u => u.AppMappings)
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Application).WithMany(a => a.UserMappings)
                .HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FiixConnection>(e => e.ToTable("FiixConnections"));

        b.Entity<HavaKacakAyari>(e => e.ToTable("HavaKacakAyarlari"));

        b.Entity<HavaKacakBildirimi>(e =>
        {
            e.ToTable("HavaKacakBildirimleri");
            e.Property(x => x.Siddet).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.KacakNoktasi).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Durum).HasConversion<string>().HasMaxLength(30);
            e.HasIndex(x => x.Zaman);
            e.HasIndex(x => x.VarlikId);
            e.HasIndex(x => x.Durum);
            e.HasIndex(x => x.IstemciAnahtari);
        });

        b.Entity<AuditLog>(e =>
        {
            e.ToTable("AuditLogs");
            e.Property(x => x.Action).HasConversion<string>().HasMaxLength(40);
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.UserId);
            // Bilinçli olarak FK yok: kullanıcı/uygulama silinse de denetim kaydı kalır.
        });
    }
}

using BYTakip.Core.Varliklar;
using Microsoft.EntityFrameworkCore;

namespace BYTakip.Infrastructure.Veri;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Olumsuzluk> Olumsuzluklar => Set<Olumsuzluk>();
    public DbSet<IsEmri> IsEmirleri => Set<IsEmri>();
    public DbSet<Makina> Makinalar => Set<Makina>();
    public DbSet<ListeDegeri> ListeDegerleri => Set<ListeDegeri>();
    public DbSet<IceAktarmaKaydi> IceAktarmaKayitlari => Set<IceAktarmaKaydi>();
    public DbSet<ModelEgitimKaydi> ModelEgitimKayitlari => Set<ModelEgitimKaydi>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Olumsuzluk>(e =>
        {
            e.ToTable("Olumsuzluklar");
            e.Property(x => x.Makina).IsRequired().HasMaxLength(32);
            e.Property(x => x.IsAdi).IsRequired().HasMaxLength(500);
            e.HasIndex(x => new { x.Kaynak, x.KaynakNo });
            e.HasIndex(x => x.Makina);
            e.HasIndex(x => x.Durum);
            e.Ignore(x => x.AdamSaat);
            e.Ignore(x => x.Kapali);
        });

        b.Entity<IsEmri>(e =>
        {
            e.ToTable("IsEmirleri");
            e.HasIndex(x => x.WoKodu).IsUnique();
            e.HasIndex(x => x.ArizaAnahtari);
            e.HasIndex(x => x.Makina);
            e.Ignore(x => x.NoMetni);
            e.HasOne(x => x.Olumsuzluk)
                .WithMany(x => x.IsEmirleri)
                .HasForeignKey(x => x.OlumsuzlukId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Makina>(e =>
        {
            e.ToTable("Makinalar");
            e.HasIndex(x => x.Kod).IsUnique();
        });

        b.Entity<ListeDegeri>(e =>
        {
            e.ToTable("ListeDegerleri");
            e.HasIndex(x => new { x.Liste, x.Deger }).IsUnique();
        });

        b.Entity<IceAktarmaKaydi>().ToTable("IceAktarmaKayitlari");
        b.Entity<ModelEgitimKaydi>().ToTable("ModelEgitimKayitlari");
    }
}

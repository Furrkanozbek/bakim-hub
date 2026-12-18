using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services.FiveWhy;

/// <summary>Analizin durumu.</summary>
public enum AnalizDurumu
{
    /// <summary>Fiix'ten geldi, henüz kimse çalışmadı.</summary>
    Bekliyor = 0,
    /// <summary>Kaydedildi ama tamamlanmadı.</summary>
    Taslak = 1,
    Tamamlandi = 2,
    /// <summary>Analiz gerekmiyor (ör. planlı duruş, yanlış kayıt).</summary>
    GerekYok = 3
}

/// <summary>
/// 1 saati geçen bir duruş için 5 Neden analizi. Fiix'ten gelen bilgiler (Fiix… alanları) yalnız okunur;
/// analiz Hub'da tutulur, Fiix'e yazılmaz.
/// </summary>
public class FiveWhyAnalizi
{
    public int Id { get; set; }

    /// <summary>Tekil kaynak anahtarı: "ot:{offline kaydı id}" ya da "wo:{iş emri id}".</summary>
    [MaxLength(64)]
    public string KaynakAnahtari { get; set; } = "";

    /// <summary>Süre nereden ölçüldü: "Offline kaydı" ya da "İş emri süresi".</summary>
    [MaxLength(40)]
    public string SureKaynagi { get; set; } = "";

    // ---- Fiix iş emri ve yer ----
    public long? FiixIsEmriId { get; set; }
    [MaxLength(50)] public string? IsEmriKodu { get; set; }
    public long? VarlikId { get; set; }
    [MaxLength(300)] public string? VarlikAdi { get; set; }
    [MaxLength(100)] public string? VarlikKodu { get; set; }
    [MaxLength(300)] public string? MakineAdi { get; set; }
    [MaxLength(100)] public string? MakineKodu { get; set; }
    /// <summary>Hub kısım adı (Banbury, Konfeksiyon …). Analiz bu kısmın yöneticilerine düşer.</summary>
    [MaxLength(100)] public string? KisimAdi { get; set; }
    [MaxLength(150)] public string? BakimTipi { get; set; }
    /// <summary>Mekanik / Elektronik / Genel (bakım tipinden).</summary>
    [MaxLength(30)] public string Disiplin { get; set; } = "Genel";

    // ---- Duruş ----
    public DateTime DurusBaslangic { get; set; }
    public DateTime? DurusBitis { get; set; }
    public int DurusDakika { get; set; }

    // ---- Fiix'ten okunan metinler ----
    [MaxLength(4000)] public string? ArizaAciklamasi { get; set; }
    [MaxLength(1000)] public string? FiixProblemKodu { get; set; }
    [MaxLength(1000)] public string? FiixNeden { get; set; }
    [MaxLength(300)] public string? FiixNedenKodu { get; set; }
    [MaxLength(300)] public string? FiixAksiyonKodu { get; set; }
    [MaxLength(1000)] public string? FiixCozum { get; set; }
    [MaxLength(4000)] public string? FiixTamamlamaNotu { get; set; }
    [MaxLength(1000)] public string? FiixDurusNedeni { get; set; }

    // ---- 5 Neden ----
    [MaxLength(500)] public string? ProblemTanimi { get; set; }
    [MaxLength(500)] public string? Neden1 { get; set; }
    [MaxLength(500)] public string? Neden2 { get; set; }
    [MaxLength(500)] public string? Neden3 { get; set; }
    [MaxLength(500)] public string? Neden4 { get; set; }
    [MaxLength(500)] public string? Neden5 { get; set; }
    [MaxLength(500)] public string? KokNeden { get; set; }

    // ---- Kök neden sınıflandırması (Hub'da; Fiix'e yazılmaz) ----
    /// <summary>6M kategorisi: Makine, Metot, Malzeme, İnsan, Ölçüm, Çevre.</summary>
    [MaxLength(50)] public string? KokNedenKategorisi { get; set; }
    [MaxLength(300)] public string? ProblemKodu { get; set; }
    [MaxLength(300)] public string? NedenKodu { get; set; }
    [MaxLength(300)] public string? AksiyonKodu { get; set; }
    /// <summary>Fiix'teki "Neden (sorunun nedeninin kısa açıklaması)" alanına yazılacak metin.</summary>
    [MaxLength(500)] public string? NedenAciklamasi { get; set; }

    // ---- Fiix'e yazım (analiz tamamlanınca) ----
    public DateTime? FiixYazimZamani { get; set; }
    [MaxLength(1000)] public string? FiixYazimMesaji { get; set; }

    // ---- Çözüm ----
    /// <summary>Arızayı gidermek için yapılan (anlık) çözüm.</summary>
    [MaxLength(1000)] public string? Cozum { get; set; }
    /// <summary>Tekrarını önlemek için kalıcı / önleyici faaliyet.</summary>
    [MaxLength(1000)] public string? OnleyiciFaaliyet { get; set; }
    [MaxLength(150)] public string? Sorumlu { get; set; }
    public DateTime? Termin { get; set; }
    [MaxLength(1000)] public string? Not { get; set; }

    /// <summary>Otomatik doldurmanın kaynakları ("Fiix açıklaması · Copilot ajanı").</summary>
    [MaxLength(500)] public string? OneriKaynagi { get; set; }

    public AnalizDurumu Durum { get; set; } = AnalizDurumu.Bekliyor;
    public DateTime OlusturmaZamani { get; set; } = DateTime.Now;
    public DateTime GuncellemeZamani { get; set; } = DateTime.Now;
    [MaxLength(150)] public string? GuncelleyenAdi { get; set; }
    [MaxLength(150)] public string? TamamlayanAdi { get; set; }
    public DateTime? TamamlanmaZamani { get; set; }

    public string[] Nedenler() => new[] { Neden1, Neden2, Neden3, Neden4, Neden5 }
        .Select(n => n ?? "").ToArray();

    public bool Acik => Durum is AnalizDurumu.Bekliyor or AnalizDurumu.Taslak;
}

/// <summary>Son tarama bilgisi (tek satır).</summary>
public class AnalizTaramaDurumu
{
    public int Id { get; set; }
    public DateTime? SonBasariliTarama { get; set; }
    public DateTime? SonDeneme { get; set; }
    [MaxLength(2000)] public string? SonMesaj { get; set; }
    public bool SonBasarili { get; set; }
    /// <summary>Bu kiracıda desteklenen iş emri alanları (virgülle); boşsa ilk taramada bulunur.</summary>
    [MaxLength(2000)] public string? WoAlanlari { get; set; }
    /// <summary>Offline (devre dışı) kayıtları okunabiliyor mu? null: denenmedi.</summary>
    public bool? OfflineKaydiVar { get; set; }
    [MaxLength(2000)] public string? OfflineAlanlari { get; set; }
}

/// <summary>
/// 5 Why analizleri ayrı bir SQLite dosyasında tutulur (BY Takip gibi): Hub veritabanı SQL Server olsa da
/// migration gerekmez. Dosya: App_Data/5-why/5-why.db
/// </summary>
public class FiveWhyDbContext(DbContextOptions<FiveWhyDbContext> options) : DbContext(options)
{
    public DbSet<FiveWhyAnalizi> Analizler => Set<FiveWhyAnalizi>();
    public DbSet<AnalizTaramaDurumu> TaramaDurumu => Set<AnalizTaramaDurumu>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<FiveWhyAnalizi>(e =>
        {
            e.ToTable("ArizaAnalizleri");   // eski ad korunur (mevcut veri)
            e.HasIndex(x => x.KaynakAnahtari).IsUnique();
            e.HasIndex(x => x.Durum);
            e.HasIndex(x => x.KisimAdi);
            e.HasIndex(x => x.DurusBaslangic);
            e.HasIndex(x => x.FiixIsEmriId);
            e.Property(x => x.Durum).HasConversion<string>().HasMaxLength(20);
        });
        b.Entity<AnalizTaramaDurumu>(e => e.ToTable("TaramaDurumu"));
    }
}

/// <summary>
/// EnsureCreated var olan tabloya sütun eklemez; sonradan eklenen sütunları SQLite'a ALTER TABLE ile ekler (veri korunur).
/// </summary>
public static class FiveWhySemasi
{
    private static readonly (string Sutun, string Tur)[] EkSutunlar =
    {
        ("KokNedenKategorisi", "TEXT"), ("ProblemKodu", "TEXT"), ("NedenKodu", "TEXT"), ("AksiyonKodu", "TEXT"),
        ("NedenAciklamasi", "TEXT"), ("FiixYazimZamani", "TEXT"), ("FiixYazimMesaji", "TEXT")
    };

    public static async Task GuncelleAsync(FiveWhyDbContext db, CancellationToken ct = default)
    {
        await db.Database.EnsureCreatedAsync(ct);
        var baglanti = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var mevcut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var komut = baglanti.CreateCommand())
            {
                komut.CommandText = "PRAGMA table_info(\"ArizaAnalizleri\");";
                await using var okuyucu = await komut.ExecuteReaderAsync(ct);
                while (await okuyucu.ReadAsync(ct)) mevcut.Add(okuyucu.GetString(1));
            }
            foreach (var (sutun, tur) in EkSutunlar)
            {
                if (mevcut.Contains(sutun)) continue;
                await using var ekle = baglanti.CreateCommand();
                ekle.CommandText = $"ALTER TABLE \"ArizaAnalizleri\" ADD COLUMN \"{sutun}\" {tur} NULL;";
                await ekle.ExecuteNonQueryAsync(ct);
            }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}

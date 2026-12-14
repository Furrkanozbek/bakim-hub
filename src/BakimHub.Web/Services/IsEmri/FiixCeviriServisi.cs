using System.Text.Json;
using BYTakip.Core.Metinler;

namespace BakimHub.Web.Services.IsEmri;

/// <summary>Ekranda düzenlenen yerel ayarlar (App_Data\is-emri\ayarlar.json).</summary>
public sealed class IsEmriYerelAyarlari
{
    /// <summary>Fiix'teki orijinal ad → ekranda gösterilecek Türkçe ad (bakım tipi, öncelik, durum).</summary>
    public Dictionary<string, string> Ceviriler { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Muayene görevlerinin sonuç adları (Fiix'e bu adlarla yazılır).</summary>
    public string MuayeneGecti { get; set; } = "Sağlam";
    public string MuayeneKaldi { get; set; } = "Arızalı";
    public string MuayeneUygulanamaz { get; set; } = "Uygulanamaz";

    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>
/// Fiix değerlerinin (bakım tipi, öncelik, iş emri durumu) ekrandaki Türkçe adları. Fiix'e her zaman kaydın kendisi (id)
/// gönderildiği için Fiix'teki orijinal ad değişmez. Öncelik: ekrandan girilen çeviri → yerleşik sözlük → orijinal ad.
/// </summary>
public sealed class FiixCeviriServisi(IWebHostEnvironment env, ILogger<FiixCeviriServisi> logger)
{
    /// <summary>Yerleşik sözlük (anahtarlar normalleştirilmiş: küçük harf, Türkçe karaktersiz).</summary>
    private static readonly Dictionary<string, string> Sozluk = new[]
    {
        // ---- bakım tipleri ----
        ("THERE IS A RISK IN MY MACHINE", "Makinemde Risk Var"),
        ("Risk on machine", "Makinemde Risk Var"),
        ("Chamber/Drum Replacement", "Hazne / Tambur Değişimi"),
        ("Setup Check and Adjustments", "Ayar Kontrolü ve Ayarlamalar"),
        ("Inspection", "Muayene / Kontrol"),
        ("Meter reading", "Sayaç Okuma"),
        ("Other", "Diğer"),
        ("Project", "Proje"),
        ("Corrective", "Düzeltici Bakım"),
        ("Corrective Maintenance", "Düzeltici Bakım"),
        ("Preventive", "Önleyici Bakım"),
        ("Preventive Maintenance", "Önleyici Bakım"),
        ("Predictive", "Kestirimci Bakım"),
        ("Emergency", "Acil"),
        ("Safety", "İş Güvenliği"),
        ("Electrical", "Elektrik"),
        ("Mechanical", "Mekanik"),
        ("Calibration", "Kalibrasyon"),
        ("Damage", "Hasar"),
        ("Breakdown", "Arıza"),
        // ---- öncelikler ----
        ("Highest", "En Yüksek"),
        ("Very High", "Çok Yüksek"),
        ("High", "Yüksek"),
        ("Medium", "Orta"),
        ("Normal", "Normal"),
        ("Low", "Düşük"),
        ("Very Low", "Çok Düşük"),
        ("Lowest", "En Düşük"),
        ("Critical", "Kritik"),
        ("Urgent", "Acil"),
        // ---- iş emri durumları ----
        ("Open", "Açık"),
        ("Requested", "Talep Edildi"),
        ("Assigned", "Atandı"),
        ("On Hold", "Beklemede"),
        ("Work In Progress", "Devam Ediyor"),
        ("In Progress", "Devam Ediyor"),
        ("Waiting for Parts", "Parça Bekleniyor"),
        ("Scheduled", "Planlandı"),
        ("Draft", "Taslak"),
        ("Closed, Completed", "Kapandı, Tamamlandı"),
        ("Closed, Incomplete", "Kapandı, Tamamlanmadı"),
        ("Closed", "Kapandı"),
        ("Completed", "Tamamlandı"),
        ("Cancelled", "İptal Edildi"),
        ("Canceled", "İptal Edildi")
    }.Aggregate(new Dictionary<string, string>(), (d, x) =>
    {
        // Aynı anahtar iki kez yazılsa bile hata vermez (ilk yazılan geçerli); büyük/küçük harf farkı Normallestir'de yok olur
        d.TryAdd(TurkceMetin.Normallestir(x.Item1), x.Item2);
        return d;
    });

    private readonly object _kilit = new();
    private IsEmriYerelAyarlari? _ayar;

    private string DosyaYolu => Path.Combine(env.ContentRootPath, "App_Data", "is-emri", "ayarlar.json");

    public IsEmriYerelAyarlari Ayar
    {
        get
        {
            lock (_kilit) return _ayar ??= Oku();
        }
    }

    /// <summary>Ekranda gösterilecek ad.</summary>
    public string Turkce(string? orijinal)
    {
        if (string.IsNullOrWhiteSpace(orijinal)) return orijinal ?? "";
        var a = Ayar;
        if (a.Ceviriler.TryGetValue(orijinal.Trim(), out var c) && !string.IsNullOrWhiteSpace(c)) return c.Trim();
        return Sozluk.TryGetValue(TurkceMetin.Normallestir(orijinal), out var s) ? s : orijinal.Trim();
    }

    /// <summary>Yerleşik sözlükteki karşılık (ayar ekranında "öneri" olarak gösterilir).</summary>
    public static string? Oneri(string? orijinal)
        => orijinal is not null && Sozluk.TryGetValue(TurkceMetin.Normallestir(orijinal), out var s) ? s : null;

    public async Task KaydetAsync(IsEmriYerelAyarlari yeni, string? kullanici)
    {
        var temiz = new IsEmriYerelAyarlari
        {
            Ceviriler = yeni.Ceviriler
                .Where(x => !string.IsNullOrWhiteSpace(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
                .ToDictionary(x => x.Key.Trim(), x => x.Value.Trim(), StringComparer.OrdinalIgnoreCase),
            MuayeneGecti = Bos(yeni.MuayeneGecti) ?? "Sağlam",
            MuayeneKaldi = Bos(yeni.MuayeneKaldi) ?? "Arızalı",
            MuayeneUygulanamaz = Bos(yeni.MuayeneUygulanamaz) ?? "Uygulanamaz",
            UpdatedAt = DateTime.UtcNow,
            UpdatedBy = kullanici
        };

        Directory.CreateDirectory(Path.GetDirectoryName(DosyaYolu)!);
        var gecici = DosyaYolu + ".tmp";
        await using (var s = File.Create(gecici))
            await JsonSerializer.SerializeAsync(s, temiz, new JsonSerializerOptions { WriteIndented = true });
        File.Move(gecici, DosyaYolu, overwrite: true);
        lock (_kilit) _ayar = temiz;
    }

    private IsEmriYerelAyarlari Oku()
    {
        try
        {
            if (File.Exists(DosyaYolu))
            {
                var a = JsonSerializer.Deserialize<IsEmriYerelAyarlari>(File.ReadAllText(DosyaYolu));
                if (a is not null)
                {
                    a.Ceviriler = new Dictionary<string, string>(a.Ceviriler, StringComparer.OrdinalIgnoreCase);
                    return a;
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "İş emri ayar dosyası okunamadı: {Yol}", DosyaYolu);
        }
        return new IsEmriYerelAyarlari();
    }

    private static string? Bos(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

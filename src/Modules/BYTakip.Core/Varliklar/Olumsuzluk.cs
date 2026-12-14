namespace BYTakip.Core.Varliklar;

/// <summary>
/// Bir Banbury makinasında tespit edilen olumsuzluk (Bakım Takip listesindeki bir satır).
/// Alanlar mevcut Excel'in sütunlarıyla birebir eşleşir; ek olarak YZ ve OpenWork alanları vardır.
/// </summary>
public class Olumsuzluk
{
    public int Id { get; set; }

    // --- Kaynak bilgisi ---
    public KayitKaynagi Kaynak { get; set; } = KayitKaynagi.Manuel;
    /// <summary>Excel'deki "No" sütunu (Kaynak + KaynakNo birlikte tekildir).</summary>
    public int? KaynakNo { get; set; }

    // --- Excel sütunları ---
    public string Makina { get; set; } = "";
    public DateTime? TespitTarihi { get; set; }
    /// <summary>Excel'deki "Tip" sütunu: Mekanik / Elektrik / Otomasyon / Proses / Yardımcı Tesis.</summary>
    public string? Disiplin { get; set; }
    public string? Ekipman { get; set; }
    public string IsAdi { get; set; } = "";
    public string? Aciklama { get; set; }
    public string? IsTipi { get; set; }
    public OncelikSeviyesi? Oncelik { get; set; }
    public OncelikKaynagi OncelikKaynagi { get; set; } = OncelikKaynagi.Yok;
    public string? SorumluBeyazYaka { get; set; }
    public string? SorumluMaviYaka { get; set; }
    public int? KisiSayisi { get; set; }
    public double? TahminiSureSaat { get; set; }
    public string? YedekParcaDurumu { get; set; }
    /// <summary>Listeler sayfasındaki "Duruş" (Evet / Hayır / Planlı Duruşta).</summary>
    public string? DurusGereksinimi { get; set; }
    public DateTime? Termin { get; set; }
    public DateTime? TamamlanmaTarihi { get; set; }
    public OlumsuzlukDurumu Durum { get; set; } = OlumsuzlukDurumu.Acik;
    public string? Not { get; set; }

    // --- Yapay zeka önceliklendirme sonucu ---
    public double? YzSkor { get; set; }
    public OncelikSeviyesi? YzOncelik { get; set; }
    /// <summary>Satır satır gerekçe metni.</summary>
    public string? YzGerekce { get; set; }
    /// <summary>Model olasılıkları, ör. "1:0.12;2:0.61;3:0.24;4:0.03".</summary>
    public string? YzOlasiliklar { get; set; }
    public bool IsgRiski { get; set; }
    public DateTime? YzHesaplamaZamani { get; set; }

    // --- OpenWork bağlantısı ---
    /// <summary>Bağlı tüm OpenWork iş emirleri OpenWork'te kapanmışsa true (kullanıcı onayı beklenir).</summary>
    public bool OpenWorkKapandiUyarisi { get; set; }
    public List<IsEmri> IsEmirleri { get; set; } = new();

    public DateTime OlusturmaZamani { get; set; } = DateTime.Now;
    public DateTime GuncellemeZamani { get; set; } = DateTime.Now;

    // --- Tekrar denetimi ---
    /// <summary>İçe aktarmada bu kaydın başka bir açık kayıtla aynı olabileceği bulunduysa o kaydın Id'si.</summary>
    public int? OlasiTekrarId { get; set; }
    /// <summary>Metin benzerliği (0–1).</summary>
    public double? OlasiTekrarSkoru { get; set; }

    // --- Hesaplanan alanlar (veritabanına yazılmaz) ---
    public double? AdamSaat => KisiSayisi.HasValue && TahminiSureSaat.HasValue
        ? KisiSayisi.Value * TahminiSureSaat.Value
        : null;

    public bool Kapali => Durum.KapaliMi();

    public bool TerminGecti(DateTime bugun) =>
        !Kapali && Termin.HasValue && Termin.Value.Date < bugun.Date;

    public int? AcikGun(DateTime bugun) =>
        TespitTarihi.HasValue
            ? (int)Math.Max(0, ((Kapali && TamamlanmaTarihi.HasValue ? TamamlanmaTarihi.Value : bugun).Date - TespitTarihi.Value.Date).TotalDays)
            : null;

    /// <summary>Excel'deki "Termin Durumu" sütununun karşılığı.</summary>
    public string TerminDurumu(DateTime bugun)
    {
        if (Durum == OlumsuzlukDurumu.Tamamlandi)
            return Termin.HasValue && TamamlanmaTarihi.HasValue && TamamlanmaTarihi.Value.Date > Termin.Value.Date
                ? "Geç tamamlandı" : "Tamamlandı";
        if (Durum == OlumsuzlukDurumu.Iptal) return "İptal";
        if (!Termin.HasValue) return "-";
        return TerminGecti(bugun) ? "Gecikti" : "Zamanında";
    }

    /// <summary>Modelin ve kuralların okuyacağı birleşik metin.</summary>
    public string YzMetni()
    {
        var parcalar = new List<string?> { IsAdi, Aciklama, Not };
        foreach (var wo in IsEmirleri)
        {
            parcalar.Add(wo.KontrolSorusu);
            parcalar.Add(wo.TeknisyenNotu);
            if (wo.KontrolSorusu is null) parcalar.Add(wo.Aciklama);
        }
        return string.Join(" . ", parcalar.Where(p => !string.IsNullOrWhiteSpace(p)));
    }
}

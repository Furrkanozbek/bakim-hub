namespace BYTakip.Core.Varliklar;

/// <summary>
/// OpenWork'ten gelen bir arıza bildirimi / iş emri. İki rapor türünden gelebilir:
/// "Open Work Order Details with Tasks" (WO numaralı) ve "Banbury Düzeltici Bakım Raporu" (WO numarasız,
/// arıza başlangıç/bitiş ve bakımcı bilgili). Aynı arıza iki rapordan da gelirse tek satırda birleşir.
/// </summary>
public class IsEmri
{
    public int Id { get; set; }

    /// <summary>OpenWork "WO Code" (tekil). Düzeltici Bakım raporunda bulunmaz.</summary>
    public int? WoKodu { get; set; }

    /// <summary>
    /// Arızanın rapordan bağımsız kimliği: makina + tetikleyen kontrol iş emri + kontrol maddesi
    /// (yoksa makina + başlangıç zamanı + açıklama). Aynı arızanın tekrar tekrar eklenmesini önler.
    /// </summary>
    public string ArizaAnahtari { get; set; } = "";

    /// <summary>Hangi rapor(lar)dan geldiği: "OpenWork", "Düzeltici Bakım" ya da ikisi.</summary>
    public string? RaporTuru { get; set; }

    public string Aciklama { get; set; } = "";
    public string? Durum { get; set; }
    public string? Oncelik { get; set; }
    public string? Tip { get; set; }
    /// <summary>OpenWork "Date Created" ya da Düzeltici Bakım "Arıza Başlangıcı".</summary>
    public DateTime? OlusturmaTarihi { get; set; }
    public DateTime? TerminTarihi { get; set; }
    public int? GecikmeGun { get; set; }

    // --- Görev (task) bilgisi ---
    public string? GorevAciklamasi { get; set; }
    public string? AtananKisi { get; set; }
    public string? Varlik { get; set; }
    public string? TamamlayanKisi { get; set; }
    public DateTime? GorevTamamlanmaTarihi { get; set; }

    // --- Düzeltici Bakım raporu alanları ---
    public DateTime? ArizaBitisi { get; set; }
    public string? Bakimci { get; set; }
    public string? TamamlamaNotu { get; set; }

    // --- Açıklamadan ayrıştırılan alanlar ---
    public string Makina { get; set; } = "";
    public string? Sonuc { get; set; }
    public string? Kategori { get; set; }
    public string? KontrolSorusu { get; set; }
    public int? UstWoKodu { get; set; }
    public string? Tetikleyen { get; set; }
    public string? Sicil { get; set; }
    public string? TeknisyenNotu { get; set; }

    // --- Senkronizasyon ---
    /// <summary>Son içe aktarılan raporda hâlâ açık görünüyorsa true.</summary>
    public bool OpenWorkAcik { get; set; } = true;
    public DateTime IlkGorulme { get; set; }
    public DateTime SonGorulme { get; set; }
    /// <summary>Bu iş emrini en son içeren raporun çalıştırılma zamanı.</summary>
    public DateTime? SonRaporZamani { get; set; }
    public DateTime? KapanmaTespitZamani { get; set; }

    public int? OlumsuzlukId { get; set; }
    public Olumsuzluk? Olumsuzluk { get; set; }

    /// <summary>Ekranda gösterilecek numara: "448" ya da (WO numarası yoksa) "↳806" (tetikleyen kontrol iş emri).</summary>
    public string NoMetni => WoKodu is { } k ? k.ToString() : UstWoKodu is { } u ? $"↳{u}" : "—";

    /// <summary>Benzerlik karşılaştırmasında kullanılan metin (kontrol maddesi + teknisyen notu).</summary>
    public string BulguMetni() =>
        KontrolSorusu is null
            ? Aciklama
            : string.Join(" . ", new[] { KontrolSorusu, TeknisyenNotu }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

namespace BakimHub.Web.Services.IsEmri;

/// <summary>
/// appsettings.json → "FiixIsEmri" bölümü. Tümü isteğe bağlıdır; boş bırakılan alanlar Fiix'ten otomatik bulunur.
/// </summary>
public sealed class FiixIsEmriAyarlari
{
    public const string Bolum = "FiixIsEmri";

    /// <summary>
    /// Görev türleri (Fiix WorkOrderTask.intTaskType). Fiix'teki türler: Genel (0), Metin (1), Sayaç okuma (2), Muayene (3).
    /// Genel = 0 ve Muayene = 3 Fiix'teki mevcut görevlerden doğrulandı; Fiix İş Emri → Ayarlar ekranı mevcut değerleri listeler.
    /// Sayaç okuma türü birim (ölçü) ister; bu yüzden varsayılan listede yoktur.
    /// </summary>
    public List<GorevTuru> GorevTurleri { get; set; } = new();

    /// <summary>İş emrinin "Estimated Labor Hours" alanının API adı. Boşsa bilinen adlar denenerek bulunur.</summary>
    public string? IsEmriTahminiSureAlani { get; set; }

    /// <summary>Labor task'ın tahmini süre alanının API adı. Boşsa bilinen adlar denenerek bulunur.</summary>
    public string? GorevTahminiSureAlani { get; set; }

    /// <summary>
    /// Fiix'te iş emrine atama görevler (labor task) üzerinden yapılır. Hiç görev girilmemiş ama kullanıcı atanmışsa,
    /// açıklamadan tek bir görev oluşturulup kullanıcıya atanır (Fiix mobil uygulamasının davranışı).
    /// </summary>
    public bool GorevsizAtamadaTekGorevAc { get; set; } = true;

    /// <summary>Varlık bağlama ve görevleri tek Fiix çağrısında (BatchRequest) gönder. Hata verirse tek tek gönderilir.</summary>
    public bool TopluIstekKullan { get; set; } = true;

    /// <summary>Fiix'te "Muayene" (Inspection) görev türünün intTaskType değeri (Fiix'ten doğrulandı: 3).</summary>
    public int MuayeneTurDegeri { get; set; } = 3;

    /// <summary>Excel'den tek seferde gönderilebilecek en fazla iş emri (Fiix günlük API kotasını korumak için).</summary>
    public int ExcelEnFazlaIsEmri { get; set; } = 100;

    public IReadOnlyList<GorevTuru> EtkinGorevTurleri => GorevTurleri.Count > 0
        ? GorevTurleri
        : new[]
        {
            new GorevTuru { Ad = "Genel", Deger = 0 },
            new GorevTuru { Ad = "Metin", Deger = 1 },
            new GorevTuru { Ad = "Muayene", Deger = 3 }
        };
}

public sealed class GorevTuru
{
    public string Ad { get; set; } = "";
    public int Deger { get; set; }
}

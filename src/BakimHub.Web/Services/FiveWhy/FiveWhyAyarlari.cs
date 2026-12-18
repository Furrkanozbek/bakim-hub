namespace BakimHub.Web.Services.FiveWhy;

/// <summary>appsettings.json → "FiveWhy" bölümü (hepsi isteğe bağlı).</summary>
public sealed class FiveWhyAyarlari
{
    public const string Bolum = "FiveWhy";

    /// <summary>Kapalıysa Fiix taranmaz (ekranlar çalışır).</summary>
    public bool Aktif { get; set; } = true;

    /// <summary>Bu süreyi (dakika) geçen duruşlar için analiz açılır.</summary>
    public int EnAzDurusDakika { get; set; } = 60;

    /// <summary>Fiix kaç dakikada bir taransın (her tarama ~3-5 API çağrısı; günlük kota 1.000).</summary>
    public int TaramaDakika { get; set; } = 60;

    /// <summary>İlk taramada kaç gün geriye bakılsın.</summary>
    public int IlkTaramaGun { get; set; } = 30;

    /// <summary>
    /// Duruş süresi nereden ölçülür:
    /// "Otomatik" — Fiix'teki ekipman devre dışı (offline → online) kayıtları + offline kaydı olmayan arıza iş emirlerinin
    ///              açılış → tamamlanma süresi (offline kaydının bitişi boşsa bağlı iş emrinin tamamlanma zamanı).
    /// "Offline"  — yalnız offline kayıtları.
    /// "IsEmri"   — arıza iş emrinin açılışından tamamlanmasına kadar geçen süre.
    /// </summary>
    public string SureKaynagi { get; set; } = "Otomatik";

    /// <summary>"IsEmri" ölçümünde dikkate alınan Fiix bakım tipleri (ad ya da id; boşsa hepsi).</summary>
    public string[] ArizaBakimTipleri { get; set; } =
    {
        "Arızi Bakım", "Mekanik Arıza", "Elektronik Arıza", "Enstruman Arızası", "Ölçüm Cihazı Arızası", "Düzeltici Bakım"
    };

    /// <summary>
    /// Bu bakım tiplerindeki duruşlar arıza sayılmaz, analiz açılmaz (ör. MES'in çevrimdışı işaretlediği planlı bakımlar).
    /// Ad ya da tam yazılış; büyük / küçük harf ve Türkçe karakter farkı önemsiz.
    /// </summary>
    public string[] HaricBakimTipleri { get; set; } = Array.Empty<string>();

    /// <summary>
    /// İş emri süresiyle ölçülen duruşlarda üst sınır (saat). Bundan uzun açık kalan iş emri (ör. parça bekleyen düzeltici bakım)
    /// duruş sayılmaz. Çevrimdışı kayıtlarına uygulanmaz.
    /// </summary>
    public int IsEmriSuresiEnFazlaSaat { get; set; } = 72;

    /// <summary>Bakım tipi adında bunlardan biri geçerse analiz "Mekanik" yöneticilerine düşer.</summary>
    public string[] MekanikAnahtarlari { get; set; } = { "mekanik" };

    /// <summary>Bakım tipi adında bunlardan biri geçerse analiz "Elektronik" yöneticilerine düşer.</summary>
    public string[] ElektronikAnahtarlari { get; set; } = { "elektronik", "elektrik", "enstruman", "olcum", "otomasyon" };

    /// <summary>
    /// Fiix iş emrinde ek olarak okunacak alan adları (ör. kiracıya özel "Neden" / "Çözüm" alanları).
    /// Bilinen adlar zaten denenir; bulunanlar 5 Why Analiz → Ayarlar bilgisinde görünür.
    /// </summary>
    public string[] EkIsEmriAlanlari { get; set; } = Array.Empty<string>();

    /// <summary>Analizi tamamlamak için girilmesi gereken en az neden sayısı (5 Neden'i ekip girer).</summary>
    public int EnAzNedenSayisi { get; set; } = 3;

    /// <summary>
    /// Analizde seçilecek ek kodlar. Fiix'in kod listeleri API'den, iş emirlerinde görülen kodlar taramadan zaten eklenir;
    /// burada Fiix'te olmayan ek kodlar verilebilir.
    /// </summary>
    public string[] ProblemKodlari { get; set; } = Array.Empty<string>();
    public string[] NedenKodlari { get; set; } = Array.Empty<string>();
    public string[] AksiyonKodlari { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Fiix'te arıza kodu listelerinin sınıf adları (boşsa "RCAProblem", "RCACause", "RCAAction" denenir). Fiix'in tam kod listeleri
    /// buradan günde bir okunur; ilk deneme başarısız olursa 5 Why Analiz ekranının altındaki mesajda görünür.
    /// </summary>
    public string[] ProblemKoduSiniflari { get; set; } = Array.Empty<string>();
    public string[] NedenKoduSiniflari { get; set; } = Array.Empty<string>();
    public string[] AksiyonKoduSiniflari { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Analiz tamamlanınca neden açıklaması, neden kodu, aksiyon kodu ve çözüm Fiix'teki iş emrine yazılsın mı.
    /// Fiix'te dolu olan alanlara dokunulmaz.
    /// </summary>
    public bool FiixeYaz { get; set; } = true;

    /// <summary>Fiix iş emrinde "Neden (kısa açıklama)" alanının adı; boşsa bilinen adaylar denenir (taramada bulunanlar).</summary>
    public string? FiixNedenMetniAlani { get; set; }

    /// <summary>Fiix iş emrinde "Çözüm (kısa açıklama)" alanının adı; boşsa bilinen adaylar denenir (taramada bulunanlar).</summary>
    public string? FiixCozumMetniAlani { get; set; }

    /// <summary>
    /// Fiix iş emrinin "Özel" sekmesindeki özel alanların sistem adları (etiket değil; Fiix → Ayarlar → Veri Sözlüğü →
    /// tblWorkOrder'daki "Name"). Boş bırakılan alana yazılmaz.
    /// </summary>
    public FiixOzelAlanAyarlari FiixOzelAlanlar { get; set; } = new();

    /// <summary>Fiix'e yazılan metinlerin en fazla uzunluğu.</summary>
    public int FiixMetinEnFazla { get; set; } = 250;

    /// <summary>İsteğe bağlı: Copilot Studio'da kurulan ajan, ekibin 5 Neden'inden kök neden ve kodları önerir ("FiveWhy:Copilot").</summary>
    public CopilotAjanAyarlari Copilot { get; set; } = new();
}

/// <summary>
/// Copilot Studio ajanı (Direct Line). Gizli anahtarı appsettings.json'a YAZMAYIN (dosya GitHub'a gider):
/// geliştirmede <c>dotnet user-secrets set "FiveWhy:Copilot:Gizli" "…"</c>,
/// sunucuda ortam değişkeni <c>FiveWhy__Copilot__Gizli</c>.
/// </summary>
public sealed class CopilotAjanAyarlari
{
    /// <summary>Kapalıysa "Copilot ile öner" düğmesi görünmez.</summary>
    public bool Aktif { get; set; }

    /// <summary>Ekranda görünen ad.</summary>
    public string AjanAdi { get; set; } = "Copilot ajanı";

    /// <summary>Copilot Studio → Ayarlar → Güvenlik → Web kanalı güvenliği → Gizli anahtar (önerilen).</summary>
    public string? Gizli { get; set; }

    /// <summary>Gizli anahtar yoksa: Copilot Studio → Kanallar → Mobil uygulama → Token uç noktası.</summary>
    public string? TokenAdresi { get; set; }

    /// <summary>
    /// Direct Line adresi. Avrupa bölgesindeki ortamlar için "https://europe.directline.botframework.com";
    /// bağlantı testi hata verirse "https://directline.botframework.com" deneyin.
    /// </summary>
    public string DirectLineAdresi { get; set; } = "https://europe.directline.botframework.com";

    /// <summary>Ajanın yanıtı için en fazla bekleme (saniye).</summary>
    public int ZamanAsimiSaniye { get; set; } = 60;

    public bool Hazir => Aktif && (!string.IsNullOrWhiteSpace(Gizli) || !string.IsNullOrWhiteSpace(TokenAdresi));
}

/// <summary>Fiix iş emri özel alanları (Özel sekmesi) → Hub analiz alanları.</summary>
public sealed class FiixOzelAlanAyarlari
{
    /// <summary>"Description of the failure" ← problem tanımı.</summary>
    public string? ArizaAciklamasi { get; set; }
    /// <summary>"WHY 1" … "WHY 5" ← 5 Neden.</summary>
    public string? Neden1 { get; set; }
    public string? Neden2 { get; set; }
    public string? Neden3 { get; set; }
    public string? Neden4 { get; set; }
    public string? Neden5 { get; set; }
    /// <summary>"Solution" ← yapılan çözüm.</summary>
    public string? Cozum { get; set; }
    /// <summary>"Plan to Implement the Solution" ← önleyici faaliyet + sorumlu + termin.</summary>
    public string? Plan { get; set; }
}


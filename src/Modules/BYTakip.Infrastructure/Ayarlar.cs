namespace BYTakip.Infrastructure;

/// <summary>appsettings.json → "BYTakip" bölümü.</summary>
public sealed class BYTakipAyarlari
{
    public const string Bolum = "BYTakip";

    /// <summary>Veritabanı, model ve kural dosyasının tutulduğu klasör (uygulama klasörüne göre göreli olabilir).</summary>
    public string VeriKlasoru { get; set; } = "App_Data";

    /// <summary>OpenWork raporlarının bırakılacağı klasör. %USERPROFILE% gibi ortam değişkenleri kullanılabilir.</summary>
    public string IzlenenKlasor { get; set; } = @"%USERPROFILE%\Desktop\By veriler";

    /// <summary>
    /// İzlenen klasörde taranacak dosyalar (";" ile ayrılmış). Rapor türü içerikten anlaşılır; OpenWork raporu
    /// olmayan dosyalar (ör. Bakım Takip .xlsx) bir kez not edilip atlanır.
    /// </summary>
    public string RaporDosyaDesenleri { get; set; } = "*.xls;OpenWork*.xlsx";

    /// <summary>
    /// Yeni bir arıza, aynı makinadaki açık bir olumsuzlukla bu orandan (0–1) fazla benziyorsa ona bağlanır
    /// (yeni kayıt açılmaz). Aynı ekipmansa +0,1 eklenir.
    /// </summary>
    public double OtomatikBirlestirmeEsigi { get; set; } = 0.55;

    /// <summary>Bu orandan fazla benzeyen kayıt varsa yeni kayıt açılır ama "olası tekrar" olarak işaretlenir.</summary>
    public double OlasiTekrarEsigi { get; set; } = 0.40;

    public bool KlasorIzlemeAktif { get; set; } = true;
    public int TaramaAraligiDakika { get; set; } = 2;

    /// <summary>true ise başarıyla işlenen raporlar "Islenenler" alt klasörüne taşınır.</summary>
    public bool IslenenDosyalariTasi { get; set; }

    /// <summary>true ise Banbury dışı varlıklara ait iş emirleri (ör. RM30-2) atlanır.</summary>
    public bool SadeceBanbury { get; set; } = true;

    /// <summary>Yeni OpenWork iş emirleri için otomatik olumsuzluk kaydı açılsın mı?</summary>
    public bool OtomatikOlumsuzlukOlustur { get; set; } = true;

    /// <summary>Model eğitimi için gereken en az etiketli (öncelikli) kayıt sayısı.</summary>
    public int MinimumEgitimOrnegi { get; set; } = 30;

    /// <summary>Son eğitimden bu yana bu kadar yeni etiket birikince model otomatik yeniden eğitilir.</summary>
    public int OtomatikEgitimEtiketEsigi { get; set; } = 10;

    /// <summary>
    /// Olumsuzlukların sonuna ekleneceği "BY - BAKIM TAKİP LİSTESİ.xlsx" dosyası (OneDrive ile eşitlenen asıl dosya).
    /// %USERPROFILE% gibi ortam değişkenleri ve {Masaustu} kullanılabilir.
    /// </summary>
    public string? BakimTakipDosyasi { get; set; }

    /// <summary>
    /// Bakım listesine eklenen satırlarda "Sorumlu (Beyaz Yaka)": disiplin (Tip) → kişi.
    /// Anahtar, disiplin metninin içinde geçiyorsa eşleşir ("Elektrik" → "Elektrik-Elektronik" de eşleşir).
    /// </summary>
    public Dictionary<string, string> DisiplinSorumlulari { get; set; } = new();

    /// <summary>Bakım listesine yazmadan önce alınan Excel yedeklerinden en fazla kaç tane saklansın.</summary>
    public int ExcelYedekSayisi { get; set; } = 30;

    /// <summary>
    /// İzlenen klasöre yeni rapor gelince kesin yeni olumsuzluklar Bakım listesine otomatik eklensin mi?
    /// ("olası tekrar" ya da kapanmış görünenler her zaman onay bekler.)
    /// </summary>
    public bool OtomatikExcelEkleme { get; set; } = true;

    /// <summary>Boşsa rapor gelince hemen; "06:30" gibi bir saat verilirse o saatten önce ekleme yapılmaz.</summary>
    public string? OtomatikEklemeSaati { get; set; }

    /// <summary>Günlük raporu doğrudan bu bilgisayardaki klasik Outlook'tan al (Power Automate gerekmez).</summary>
    public bool OutlookIzlemeAktif { get; set; } = true;

    /// <summary>Konusunda bu metin geçen maillerin .xls/.xlsx ekleri alınır (Türkçe karakter/büyük harf farkı önemsiz).</summary>
    public string OutlookKonuFiltresi { get; set; } = "Banbury Düzeltici Bakim Raporu";

    /// <summary>Boşsa Gelen Kutusu; mailler bir kuralla taşınıyorsa Gelen Kutusu altındaki yol, ör. "Raporlar" ya da "Raporlar/OpenWork".</summary>
    public string? OutlookKlasoru { get; set; }

    /// <summary>Kaç gün geriye bakılsın (bilgisayar kapalıyken gelen raporlar da alınsın diye).</summary>
    public int OutlookGeriBakisGun { get; set; } = 7;

    /// <summary>Outlook kaç dakikada bir kontrol edilsin.</summary>
    public int OutlookTaramaDakika { get; set; } = 5;
}

/// <summary>Mutlak dosya yolları (uygulama başlarken bir kez çözülür).</summary>
public sealed class VeriYollari
{
    public VeriYollari(BYTakipAyarlari ayar, string icerikKoku)
    {
        VeriKlasoru = Path.IsPathRooted(ayar.VeriKlasoru)
            ? ayar.VeriKlasoru
            : Path.GetFullPath(Path.Combine(icerikKoku, ayar.VeriKlasoru));
        Directory.CreateDirectory(VeriKlasoru);
        Directory.CreateDirectory(ModelKlasoru);

        var izlenen = YolCoz(ayar.IzlenenKlasor);
        IzlenenKlasor = izlenen is null ? null : Path.GetFullPath(izlenen);
        if (IzlenenKlasor is not null && ayar.KlasorIzlemeAktif)
        {
            try { Directory.CreateDirectory(IzlenenKlasor); }
            catch (Exception) { /* izleyici "bulunamadı" uyarısı gösterir */ }
        }

        var bakim = YolCoz(ayar.BakimTakipDosyasi);
        BakimTakipDosyasi = bakim is null ? null : Path.GetFullPath(bakim);
    }

    /// <summary>
    /// Ortam değişkenlerini açar; {Masaustu} Windows'un gerçek Masaüstü klasörüne çevrilir
    /// (OneDrive'a yönlendirilmiş Masaüstü dahil, ör. "OneDrive - Prometeon\Desktop").
    /// </summary>
    public static string? YolCoz(string? yol)
    {
        if (string.IsNullOrWhiteSpace(yol)) return null;
        var masaustu = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var sonuc = yol.Replace("{Masaustu}", masaustu, StringComparison.OrdinalIgnoreCase);
        sonuc = Environment.ExpandEnvironmentVariables(sonuc);

        // Eski ayar "%USERPROFILE%\Desktop\..." ise ve o klasör yoksa (Masaüstü OneDrive'a taşınmış), gerçek Masaüstünü kullan
        var eskiMasaustu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop");
        if (!string.IsNullOrEmpty(masaustu) && sonuc.StartsWith(eskiMasaustu + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !Directory.Exists(eskiMasaustu))
            sonuc = masaustu + sonuc[eskiMasaustu.Length..];
        return sonuc;
    }

    public string VeriKlasoru { get; }
    public string VeritabaniYolu => Path.Combine(VeriKlasoru, "bytakip.db");
    public string ModelKlasoru => Path.Combine(VeriKlasoru, "model");
    public string ModelYolu => Path.Combine(ModelKlasoru, "oncelik-modeli.zip");
    public string ModelBilgiYolu => Path.Combine(ModelKlasoru, "oncelik-modeli.json");
    public string KuralDosyasi => Path.Combine(VeriKlasoru, "oncelik-kurallari.json");
    public string? IzlenenKlasor { get; }
    public string? BakimTakipDosyasi { get; }
    /// <summary>Bakım listesine yazmadan önce alınan Excel yedekleri.</summary>
    public string ExcelYedekKlasoru => Path.Combine(VeriKlasoru, "excel-yedek");
}

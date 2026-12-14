namespace BYTakip.Core.Oncelik;

/// <summary>
/// YZ önceliklendirmesinin ayarlanabilir parametreleri. Uygulama ilk çalıştığında
/// App_Data/oncelik-kurallari.json dosyasına yazılır; dosya düzenlenip "Kuralları yeniden yükle"
/// denildiğinde yeni değerler kullanılır (derleme gerekmez).
/// </summary>
public sealed class OncelikAyarlari
{
    /// <summary>Model yokken (veya hiçbir kural tetiklenmediğinde) başlangıç skoru.</summary>
    public double TabanSkor { get; set; } = 50;

    /// <summary>Eğitilmiş model varken kural puanlarının çarpanı. Model yokken kurallar tam ağırlıkla (1.0) uygulanır.</summary>
    public double KuralAgirligiModelVarken { get; set; } = 0.4;

    public EsikAyarlari Esikler { get; set; } = new();
    public SinifSkorAyarlari SinifSkorlari { get; set; } = new();
    public BaglamAyarlari Baglam { get; set; } = new();
    public List<OncelikKurali> Kurallar { get; set; } = new();

    public static OncelikAyarlari Varsayilan() => new()
    {
        Kurallar = new List<OncelikKurali>
        {
            new()
            {
                Ad = "ISG_KRITIK", Aciklama = "İş güvenliği / emniyet riski", Puan = 25, TabanSkor = 85, Isg = true,
                Kaliplar = { "emniyet", "acil stop", "acil durdur", "yangin", "kivilcim", "topraklama", "kacak akim", "elektrik carp", "is guvenligi" }
            },
            new()
            {
                Ad = "ISG_BYPASS", Aciklama = "Emniyet sensörü / ışık perdesi devre dışı", Puan = 25, TabanSkor = 85, Isg = true,
                Kaliplar = { "isik perde", "sensor", "switch", "kilit", "fotosel" },
                GerekliKaliplar = { "bypass", "by pass", "baypas", "iptal", "devre disi", "kopru" }
            },
            new()
            {
                Ad = "BYPASS", Aciklama = "Bypass'lı / devre dışı bırakılmış sistem", Puan = 15,
                Kaliplar = { "bypass", "by pass", "baypas" }
            },
            new()
            {
                Ad = "ISG_FIZIKSEL", Aciklama = "Koruyucu / muhafaza eksikliği", Puan = 10,
                Kaliplar = { "koruyucu", "muhafaza", "fan kapag", "eksik kapak", "kafes", "isik perde" }
            },
            new()
            {
                Ad = "DURUS", Aciklama = "Üretimi durduran / fonksiyonu kaybeden arıza", Puan = 20,
                Kaliplar = { "calismiyor", "calismamakta", "durdu", "durus", "devreden cik", "devre disi", "kesmiyor", "kesim yapmiyor",
                             "kapatmiyor", "acmiyor", "kabul etmiyor", "mal goruyor", "atiyor", "hata veriyor", "alarm veriyor", "yapmiyor", "calismadi" }
            },
            new()
            {
                Ad = "ACILIYET", Aciklama = "Metinde aciliyet ifadesi", Puan = 15,
                Kaliplar = { "=acil", "=acilen", "hemen", "kritik", "tehlike" }
            },
            new()
            {
                Ad = "SEVIYE", Aciklama = "Yağ / sıvı seviyesi düşük", Puan = 15,
                Kaliplar = { "seviye dusuk", "seviyesi cok dusuk", "dibe", "seviye kritik" }
            },
            new()
            {
                Ad = "KACAK", Aciklama = "Yağ / hava / su kaçağı", Puan = 12,
                Kaliplar = { "kaca", "kacag", "sizint", "sizma", "sizdir" }
            },
            new()
            {
                Ad = "HASAR", Aciklama = "Aşınma / kırık / boşluk / vuruntu", Puan = 8,
                Kaliplar = { "asin", "catla", "kirik", "kiril", "kopa", "kopuk", "deform", "dagin", "bosluk", "vuruntu", "yamuk",
                             "kesik", "hasar", "bitik", "bitmis", "yirt", "gevs" }
            },
            new()
            {
                Ad = "KALITE", Aciklama = "Ürün kalitesi / istif / kesim problemi", Puan = 8,
                Kaliplar = { "kesim", "istif", "kirpinti", "katlan", "devril", "yapis", "sarili" }
            },
            new()
            {
                Ad = "SES_ISI", Aciklama = "Anormal ses / ısınma / titreşim", Puan = 5,
                Kaliplar = { "ses", "uguldu", "isinma", "sicak", "titres" }
            },
            new()
            {
                Ad = "DUSUK_ETKI", Aciklama = "Temizlik / iyileştirme / takip niteliğinde iş", Puan = -12,
                Kaliplar = { "temizlik", "temizlen", "boya", "etiket", "takip", "gozlem", "iyilestir", "estetik" }
            },
        }
    };
}

public sealed class OncelikKurali
{
    public string Ad { get; set; } = "";
    public string Aciklama { get; set; } = "";
    /// <summary>Skora eklenecek puan (negatif olabilir).</summary>
    public double Puan { get; set; }
    /// <summary>Doluysa skor en az bu değere çekilir (ör. İSG → Acil).</summary>
    public double? TabanSkor { get; set; }
    /// <summary>İş güvenliği kuralı mı? (listede İSG işareti gösterilir)</summary>
    public bool Isg { get; set; }
    /// <summary>Herhangi biri geçerse kural tetiklenir. Türkçe karakter kullanılabilir; karşılaştırma normalleştirilerek yapılır.</summary>
    public List<string> Kaliplar { get; set; } = new();
    /// <summary>Doluysa, Kaliplar'a ek olarak bunlardan biri de geçmelidir.</summary>
    public List<string> GerekliKaliplar { get; set; } = new();
}

public sealed class EsikAyarlari
{
    public double Acil { get; set; } = 82.5;
    public double Yuksek { get; set; } = 57.5;
    public double Orta { get; set; } = 30;
}

/// <summary>Model olasılıklarını 0–100 skora çevirirken her sınıfın değeri.</summary>
public sealed class SinifSkorAyarlari
{
    public double Acil { get; set; } = 95;
    public double Yuksek { get; set; } = 70;
    public double Orta { get; set; } = 45;
    public double Dusuk { get; set; } = 15;
}

public sealed class BaglamAyarlari
{
    /// <summary>Açık kaldığı her hafta için puan.</summary>
    public double HaftalikYasPuani { get; set; } = 2;
    public double MaksimumYasPuani { get; set; } = 8;
    public double TerminGecikmePuani { get; set; } = 10;
    /// <summary>Aynı kontrol maddesi için tekrar açılan her OpenWork iş emri için puan.</summary>
    public double TekrarBasinaPuan { get; set; } = 5;
    public double MaksimumTekrarPuani { get; set; } = 15;
    /// <summary>Makina kritikliği 3'ten her bir seviye sapma için puan (5 → +2×puan, 1 → −2×puan).</summary>
    public double KritiklikBasinaPuan { get; set; } = 4;
    public double YedekYokPuani { get; set; } = 4;
}

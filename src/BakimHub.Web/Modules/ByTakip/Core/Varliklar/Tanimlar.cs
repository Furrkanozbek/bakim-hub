namespace BYTakip.Core.Varliklar;

public class Makina
{
    public int Id { get; set; }
    /// <summary>Normalleştirilmiş kod: BY1, BY2 ...</summary>
    public string Kod { get; set; } = "";
    public string? Ad { get; set; }
    /// <summary>1 (düşük) – 5 (çok kritik). Varsayılan 3; YZ skoruna bağlam puanı olarak eklenir.</summary>
    public int Kritiklik { get; set; } = 3;
    public bool Aktif { get; set; } = true;
}

/// <summary>Excel'deki "Listeler" sayfasının karşılığı (açılır liste değerleri).</summary>
public class ListeDegeri
{
    public int Id { get; set; }
    public string Liste { get; set; } = "";
    public string Deger { get; set; } = "";
    public int Sira { get; set; }
}

public static class ListeAdlari
{
    public const string Disiplin = "Disiplin";
    public const string Ekipman = "Ekipman";
    public const string IsTipi = "IsTipi";
    public const string BeyazYaka = "BeyazYaka";
    public const string MaviYaka = "MaviYaka";
    public const string YedekParca = "YedekParca";
    public const string Durus = "Durus";

    public static readonly (string Ad, string Baslik)[] Tumu =
    {
        (Disiplin, "Disiplin (Tip)"),
        (Ekipman, "Ekipman / Bölüm"),
        (IsTipi, "İş Tipi"),
        (BeyazYaka, "Sorumlu (Beyaz Yaka)"),
        (MaviYaka, "Sorumlu Personel (Mavi Yaka)"),
        (YedekParca, "Yedek Parça Durumu"),
        (Durus, "Duruş"),
    };
}

public class IceAktarmaKaydi
{
    public int Id { get; set; }
    public DateTime Zaman { get; set; } = DateTime.Now;
    public string Tur { get; set; } = "";
    public string DosyaAdi { get; set; } = "";
    public string? DosyaHash { get; set; }
    public DateTime? RaporZamani { get; set; }
    public bool Basarili { get; set; }
    public string? Ozet { get; set; }
    public string? Hata { get; set; }
}

public class ModelEgitimKaydi
{
    public int Id { get; set; }
    public DateTime Zaman { get; set; } = DateTime.Now;
    public int OrnekSayisi { get; set; }
    public string? SinifDagilimi { get; set; }
    /// <summary>Çapraz doğrulamada modelin tam isabet oranı (0–1).</summary>
    public double? ModelDogruluk { get; set; }
    /// <summary>Çapraz doğrulamada en fazla bir seviye sapma oranı (0–1).</summary>
    public double? ModelBirSeviyeDogruluk { get; set; }
    /// <summary>Model + kurallar (hibrit) tam isabet oranı (0–1).</summary>
    public double? HibritDogruluk { get; set; }
    public double? HibritBirSeviyeDogruluk { get; set; }
    public string? Not { get; set; }
}

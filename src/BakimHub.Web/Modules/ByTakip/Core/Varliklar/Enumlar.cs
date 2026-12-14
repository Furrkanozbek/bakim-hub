using BYTakip.Core.Metinler;

namespace BYTakip.Core.Varliklar;

/// <summary>Kaydın sisteme nereden geldiği.</summary>
public enum KayitKaynagi
{
    Bakim = 1,
    Imalat = 2,
    OpenWork = 3,
    Manuel = 4
}

public enum OlumsuzlukDurumu
{
    Acik = 1,
    Planlandi = 2,
    DevamEdiyor = 3,
    ParcaBekliyor = 4,
    Tamamlandi = 5,
    Iptal = 6
}

/// <summary>Bakım Takip Excel'indeki "1-Acil ... 4-Düşük" ölçeği ile birebir aynı.</summary>
public enum OncelikSeviyesi
{
    Acil = 1,
    Yuksek = 2,
    Orta = 3,
    Dusuk = 4
}

/// <summary>Önceliğin kim tarafından belirlendiği. Model yalnızca insan onaylı önceliklerden öğrenir.</summary>
public enum OncelikKaynagi
{
    Yok = 0,
    ExcelGecmisi = 1,
    Kullanici = 2,
    YzOnerisiKabul = 3
}

public static class EnumMetinleri
{
    public static string Metin(this OncelikSeviyesi o) => o switch
    {
        OncelikSeviyesi.Acil => "1-Acil",
        OncelikSeviyesi.Yuksek => "2-Yüksek",
        OncelikSeviyesi.Orta => "3-Orta",
        OncelikSeviyesi.Dusuk => "4-Düşük",
        _ => o.ToString()
    };

    public static string KisaMetin(this OncelikSeviyesi o) => o switch
    {
        OncelikSeviyesi.Acil => "Acil",
        OncelikSeviyesi.Yuksek => "Yüksek",
        OncelikSeviyesi.Orta => "Orta",
        OncelikSeviyesi.Dusuk => "Düşük",
        _ => o.ToString()
    };

    public static string Metin(this OlumsuzlukDurumu d) => d switch
    {
        OlumsuzlukDurumu.Acik => "Açık",
        OlumsuzlukDurumu.Planlandi => "Planlandı",
        OlumsuzlukDurumu.DevamEdiyor => "Devam Ediyor",
        OlumsuzlukDurumu.ParcaBekliyor => "Parça Bekliyor",
        OlumsuzlukDurumu.Tamamlandi => "Tamamlandı",
        OlumsuzlukDurumu.Iptal => "İptal",
        _ => d.ToString()
    };

    public static string Metin(this KayitKaynagi k) => k switch
    {
        KayitKaynagi.Bakim => "Bakım",
        KayitKaynagi.Imalat => "İmalat",
        KayitKaynagi.OpenWork => "OpenWork",
        KayitKaynagi.Manuel => "Manuel",
        _ => k.ToString()
    };

    public static string Metin(this OncelikKaynagi k) => k switch
    {
        OncelikKaynagi.Yok => "Belirlenmedi",
        OncelikKaynagi.ExcelGecmisi => "Excel geçmişi",
        OncelikKaynagi.Kullanici => "Kullanıcı",
        OncelikKaynagi.YzOnerisiKabul => "YZ önerisi kabul edildi",
        _ => k.ToString()
    };

    public static bool KapaliMi(this OlumsuzlukDurumu d) =>
        d is OlumsuzlukDurumu.Tamamlandi or OlumsuzlukDurumu.Iptal;

    /// <summary>"1-Acil", "acil", "2", "Yüksek" gibi metinleri öncelik seviyesine çevirir.</summary>
    public static OncelikSeviyesi? OncelikCoz(string? metin)
    {
        if (string.IsNullOrWhiteSpace(metin)) return null;
        var n = TurkceMetin.Normallestir(metin);
        if (n.StartsWith('1') || n.Contains("acil")) return OncelikSeviyesi.Acil;
        if (n.StartsWith('2') || n.Contains("yuksek") || n.Contains("high")) return OncelikSeviyesi.Yuksek;
        if (n.StartsWith('3') || n.Contains("orta") || n.Contains("medium")) return OncelikSeviyesi.Orta;
        if (n.StartsWith('4') || n.Contains("dusuk") || n.Contains("low")) return OncelikSeviyesi.Dusuk;
        return null;
    }

    /// <summary>Listeler sayfasındaki durum metinlerini enum'a çevirir.</summary>
    public static OlumsuzlukDurumu? DurumCoz(string? metin)
    {
        if (string.IsNullOrWhiteSpace(metin)) return null;
        var n = TurkceMetin.Normallestir(metin);
        if (n.StartsWith("tamamlan")) return OlumsuzlukDurumu.Tamamlandi;
        if (n.StartsWith("iptal")) return OlumsuzlukDurumu.Iptal;
        if (n.StartsWith("planlan")) return OlumsuzlukDurumu.Planlandi;
        if (n.StartsWith("devam")) return OlumsuzlukDurumu.DevamEdiyor;
        if (n.StartsWith("parca bek")) return OlumsuzlukDurumu.ParcaBekliyor;
        if (n.StartsWith("acik")) return OlumsuzlukDurumu.Acik;
        return null;
    }
}

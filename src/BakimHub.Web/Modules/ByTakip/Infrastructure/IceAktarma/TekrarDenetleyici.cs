using System.Globalization;
using BYTakip.Core.Metinler;
using BYTakip.Core.OpenWork;
using BYTakip.Core.Varliklar;

namespace BYTakip.Infrastructure.IceAktarma;

public sealed record EslesmeAdayi(Olumsuzluk Kayit, double Skor);

/// <summary>
/// Aynı arızanın ikinci kez kayıt olarak açılmasını önler. Bir bildirim, aynı makinadaki açık olumsuzluklarla
/// metin benzerliğine göre karşılaştırılır; aynı ekipman ise skora +0,1 eklenir.
/// </summary>
public static class TekrarDenetleyici
{
    public const double EkipmanBonusu = 0.1;

    public static string OlumsuzlukMetni(Olumsuzluk o) => $"{o.IsAdi} . {o.Aciklama}";

    /// <param name="aciklamayiAyricaKarsilastir">
    /// true ise adayın açıklaması (OpenWork teknisyen notu) tek başına da karşılaştırılır, yüksek olan skor alınır.
    /// Excel'e elle yazılan satırlar çoğunlukla yalnızca teknisyen notunu içerir; kontrol sorusu ("... sağlam mı?")
    /// karşılaştırmaya katılınca aynı arıza düşük skor alıyordu (gerçek dosyada 96 kaydın 77'si yerine 91'i eşleşir).
    /// </param>
    public static EslesmeAdayi? EnBenzer(string metin, string makina, string? ekipman, IEnumerable<Olumsuzluk> adaylar,
        Olumsuzluk? haric = null, bool aciklamayiAyricaKarsilastir = false)
    {
        EslesmeAdayi? enIyi = null;
        foreach (var a in adaylar)
        {
            if (ReferenceEquals(a, haric) || a.Kapali || !string.Equals(a.Makina, makina, StringComparison.OrdinalIgnoreCase))
                continue;
            var skor = MetinBenzerligi.Benzerlik(metin, OlumsuzlukMetni(a));
            if (aciklamayiAyricaKarsilastir && !string.IsNullOrWhiteSpace(a.Aciklama))
                skor = Math.Max(skor, MetinBenzerligi.Benzerlik(metin, a.Aciklama));
            if (!string.IsNullOrWhiteSpace(ekipman) && string.Equals(a.Ekipman, ekipman, StringComparison.OrdinalIgnoreCase))
                skor += EkipmanBonusu;
            if (enIyi is null || skor > enIyi.Skor) enIyi = new EslesmeAdayi(a, skor);
        }
        return enIyi;
    }
}

/// <summary>Bir OpenWork bildiriminden olumsuzluk kaydı oluşturur.</summary>
public static class OlumsuzlukFabrikasi
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static Olumsuzluk IsEmrinden(IsEmri wo, string? ekipman, string? disiplin,
        IReadOnlyDictionary<string, string>? disiplinSorumlulari = null)
    {
        var o = new Olumsuzluk
        {
            Kaynak = KayitKaynagi.OpenWork,
            Makina = wo.Makina,
            TespitTarihi = wo.OlusturmaTarihi?.Date,
            Disiplin = disiplin,
            Ekipman = ekipman,
            IsAdi = Kisalt(SoruBasligi(wo.KontrolSorusu) ?? TurkceMetin.Temizle(wo.Aciklama) ?? $"OpenWork bildirimi {wo.NoMetni}", 480),
            Aciklama = wo.KontrolSorusu is null ? null : wo.TeknisyenNotu,
            IsTipi = "Arıza Onarım",
            SorumluBeyazYaka = disiplin is not null && disiplinSorumlulari is not null
                               && disiplinSorumlulari.TryGetValue(disiplin, out var s) ? s : null,
            Durum = OlumsuzlukDurumu.Acik,
            Not = $"OpenWork {(wo.WoKodu is null ? "bildirimi" : "WO")} {wo.NoMetni}"
                  + (wo.Sonuc is null ? "" : $" ({wo.Sonuc})")
                  + (wo.Kategori is null ? "" : $" – {wo.Kategori}"),
        };

        if (!wo.OpenWorkAcik)
        {
            o.Durum = OlumsuzlukDurumu.Tamamlandi;
            o.TamamlanmaTarihi = (wo.ArizaBitisi ?? wo.KapanmaTespitZamani)?.Date;
            if (!string.IsNullOrWhiteSpace(wo.TamamlamaNotu) || !string.IsNullOrWhiteSpace(wo.Bakimci))
                o.Not += $" · Tamamlayan: {wo.Bakimci} {wo.TamamlamaNotu}".TrimEnd();
        }

        o.IsEmirleri.Add(wo);
        wo.Olumsuzluk = o;
        return o;
    }

    public static (string? Ekipman, string? Disiplin) Ekipman(IsEmri wo) =>
        EkipmanEslestirici.Esle(wo.Kategori, wo.KontrolSorusu ?? wo.Aciklama);

    private static string? SoruBasligi(string? soru)
    {
        var t = TurkceMetin.Temizle(soru);
        if (t is null) return null;
        t = t.Replace(" ?", "?");
        return char.ToUpper(t[0], Tr) + t[1..];
    }

    internal static string Kisalt(string? s, int uzunluk)
    {
        s ??= "";
        return s.Length <= uzunluk ? s : s[..uzunluk].TrimEnd() + "…";
    }
}

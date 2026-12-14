using System.Globalization;
using BYTakip.Core.Metinler;
using BYTakip.Core.Varliklar;

namespace BYTakip.Core.Oncelik;

public sealed record BaglamBilgisi(
    int? AcikGun,
    bool TerminGecti,
    int TekrarSayisi,
    int MakinaKritiklik,
    string? YedekParcaDurumu);

public sealed record OncelikSonucu(
    double Skor,
    OncelikSeviyesi Seviye,
    bool IsgRiski,
    IReadOnlyList<string> Gerekceler,
    IReadOnlyDictionary<OncelikSeviyesi, double>? Olasiliklar);

/// <summary>
/// Hibrit önceliklendirme:
///   skor = Σ P(sınıf)·sınıfSkoru  (yerel ML.NET modeli; model yoksa TabanSkor)
///        + α · Σ kural puanları     (α = 0.4 model varken, 1.0 model yokken)
///        + bağlam puanları          (yaş, termin, tekrar, makina kritikliği, yedek parça)
///   İSG kuralı tetiklendiyse skor en az kuralın taban skoruna çekilir.
/// </summary>
public static class OncelikHesaplayici
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static OncelikSonucu Hesapla(
        IReadOnlyDictionary<OncelikSeviyesi, double>? olasiliklar,
        KuralSonucu kural,
        BaglamBilgisi? baglam,
        OncelikAyarlari a)
    {
        var gerekceler = new List<string>();
        double skor;
        double kuralAgirligi;

        if (olasiliklar is { Count: > 0 })
        {
            skor = olasiliklar.Sum(p => p.Value * SinifSkoru(p.Key, a.SinifSkorlari));
            kuralAgirligi = a.KuralAgirligiModelVarken;
            var enOlasi = olasiliklar.MaxBy(p => p.Value);
            gerekceler.Add($"Model tahmini: {enOlasi.Key.KisaMetin()} (%{(enOlasi.Value * 100).ToString("0", Tr)}) → {skor.ToString("0", Tr)} puan");
        }
        else
        {
            skor = a.TabanSkor;
            kuralAgirligi = 1.0;
            gerekceler.Add($"Model henüz eğitilmedi: yalnızca kurallar kullanıldı (başlangıç {a.TabanSkor.ToString("0", Tr)})");
        }

        foreach (var e in kural.Eslesmeler)
        {
            var puan = e.Puan * kuralAgirligi;
            skor += puan;
            var taban = e.TabanSkor.HasValue ? $", en az {SeviyeBul(e.TabanSkor.Value, a).KisaMetin()}" : "";
            gerekceler.Add($"{(e.Isg ? "⚠ " : "")}{e.Aciklama} (\"{e.Kalip}\") {Isaretli(puan)}{taban}");
        }

        if (baglam is not null)
        {
            var b = a.Baglam;
            if (baglam.AcikGun is > 6)
            {
                var p = Math.Min(baglam.AcikGun.Value / 7 * b.HaftalikYasPuani, b.MaksimumYasPuani);
                if (p > 0) { skor += p; gerekceler.Add($"{baglam.AcikGun} gündür açık {Isaretli(p)}"); }
            }
            if (baglam.TerminGecti && b.TerminGecikmePuani != 0)
            {
                skor += b.TerminGecikmePuani;
                gerekceler.Add($"Termin geçti {Isaretli(b.TerminGecikmePuani)}");
            }
            if (baglam.TekrarSayisi > 0)
            {
                var p = Math.Min(baglam.TekrarSayisi * b.TekrarBasinaPuan, b.MaksimumTekrarPuani);
                skor += p;
                gerekceler.Add($"OpenWork'te {baglam.TekrarSayisi + 1} kez tekrar eden bulgu {Isaretli(p)}");
            }
            if (baglam.MakinaKritiklik != 3)
            {
                var p = (baglam.MakinaKritiklik - 3) * b.KritiklikBasinaPuan;
                skor += p;
                gerekceler.Add($"Makina kritikliği {baglam.MakinaKritiklik}/5 {Isaretli(p)}");
            }
            var yedek = TurkceMetin.Normallestir(baglam.YedekParcaDurumu);
            if (b.YedekYokPuani != 0 && (yedek.StartsWith("yedek yok") || yedek.StartsWith("siparis edilecek")))
            {
                skor += b.YedekYokPuani;
                gerekceler.Add($"Yedek parça yok / sipariş edilmedi (temin süresi riski) {Isaretli(b.YedekYokPuani)}");
            }
        }

        skor = Math.Clamp(skor, 0, 100);
        if (kural.TabanSkor > skor)
        {
            skor = kural.TabanSkor;
        }

        return new OncelikSonucu(Math.Round(skor, 1), SeviyeBul(skor, a), kural.IsgRiski, gerekceler, olasiliklar);
    }

    public static OncelikSeviyesi SeviyeBul(double skor, OncelikAyarlari a) =>
        skor >= a.Esikler.Acil ? OncelikSeviyesi.Acil
        : skor >= a.Esikler.Yuksek ? OncelikSeviyesi.Yuksek
        : skor >= a.Esikler.Orta ? OncelikSeviyesi.Orta
        : OncelikSeviyesi.Dusuk;

    public static double SinifSkoru(OncelikSeviyesi s, SinifSkorAyarlari a) => s switch
    {
        OncelikSeviyesi.Acil => a.Acil,
        OncelikSeviyesi.Yuksek => a.Yuksek,
        OncelikSeviyesi.Orta => a.Orta,
        _ => a.Dusuk
    };

    /// <summary>"1:0.12;2:0.61" biçimine çevirir (veritabanında saklamak için).</summary>
    public static string OlasilikMetni(IReadOnlyDictionary<OncelikSeviyesi, double> o) =>
        string.Join(';', o.OrderBy(p => p.Key).Select(p => $"{(int)p.Key}:{p.Value.ToString("0.###", CultureInfo.InvariantCulture)}"));

    public static Dictionary<OncelikSeviyesi, double> OlasilikCoz(string? metin)
    {
        var sonuc = new Dictionary<OncelikSeviyesi, double>();
        if (string.IsNullOrWhiteSpace(metin)) return sonuc;
        foreach (var parca in metin.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = parca.Split(':');
            if (kv.Length == 2 && int.TryParse(kv[0], out var k) && Enum.IsDefined(typeof(OncelikSeviyesi), k)
                && double.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                sonuc[(OncelikSeviyesi)k] = v;
        }
        return sonuc;
    }

    private static string Isaretli(double p) => (p >= 0 ? "+" : "") + p.ToString("0.#", Tr);
}

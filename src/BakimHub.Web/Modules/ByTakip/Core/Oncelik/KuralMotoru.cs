using BYTakip.Core.Metinler;

namespace BYTakip.Core.Oncelik;

public sealed record KuralEslesmesi(string Ad, string Aciklama, double Puan, double? TabanSkor, bool Isg, string Kalip);

public sealed record KuralSonucu(IReadOnlyList<KuralEslesmesi> Eslesmeler)
{
    public double ToplamPuan => Eslesmeler.Sum(e => e.Puan);
    public double TabanSkor => Eslesmeler.Select(e => e.TabanSkor ?? 0).DefaultIfEmpty(0).Max();
    public bool IsgRiski => Eslesmeler.Any(e => e.Isg);
}

/// <summary>
/// Alan bilgisine dayalı, açıklanabilir anahtar kelime kuralları. Her kural en fazla bir kez puan verir.
/// Kalıplar kök eşleşmesidir ("kaca" → kaçak, kaçağı); başına "=" konan kalıp tam kelime ister ("=acil").
/// </summary>
public static class KuralMotoru
{
    public static KuralSonucu Degerlendir(string? metin, OncelikAyarlari ayarlar)
    {
        var kelimeler = TurkceMetin.Kelimeler(TurkceMetin.Normallestir(metin));
        var eslesmeler = new List<KuralEslesmesi>();
        if (kelimeler.Length == 0) return new KuralSonucu(eslesmeler);

        foreach (var kural in ayarlar.Kurallar)
        {
            var kalip = IlkEslesen(kelimeler, kural.Kaliplar);
            if (kalip is null) continue;
            if (kural.GerekliKaliplar.Count > 0 && IlkEslesen(kelimeler, kural.GerekliKaliplar) is null) continue;
            eslesmeler.Add(new KuralEslesmesi(kural.Ad, kural.Aciklama, kural.Puan, kural.TabanSkor, kural.Isg, kalip));
        }
        return new KuralSonucu(eslesmeler);
    }

    private static string? IlkEslesen(string[] kelimeler, IEnumerable<string> kaliplar)
    {
        foreach (var k in kaliplar)
        {
            // "=acil" → yalnızca tam kelime "acil" (kök eşleşmesi değil; "açılmıyor" ile karışmasın)
            var tam = k.StartsWith('=');
            var kalip = TurkceMetin.Normallestir(tam ? k[1..] : k);
            if (TurkceMetin.KalipIceriyor(kelimeler, kalip, tam)) return tam ? k[1..] : k;
        }
        return null;
    }
}

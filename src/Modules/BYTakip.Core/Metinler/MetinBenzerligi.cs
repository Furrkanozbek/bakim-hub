namespace BYTakip.Core.Metinler;

/// <summary>
/// İki arıza metninin ne kadar benzediğini 0–1 arasında ölçer (yerel, API'siz).
/// Yarısı kelime köklerinin (ilk 5 harf) örtüşmesi, yarısı harf üçlülerinin örtüşmesidir (Jaccard).
/// Türkçe karaktersiz ve yazım hatalı notlarda da çalışır: "Baski pistonu gilen contasinda var" ↔
/// "Baskı pistonu gilen contasında kaçak var" ≈ 0,9. "var / mı / kontrol / sağlam" gibi her metinde
/// geçen kelimeler hesaba katılmaz.
/// </summary>
public static class MetinBenzerligi
{
    private static readonly HashSet<string> DurakKelimeler = new(StringComparer.Ordinal)
    {
        "var", "mi", "mu", "ve", "ile", "bir", "da", "de", "icin", "olan", "yok", "normal", "saglam",
        "kontrol", "kontrolu", "kontrolleri", "edilmeli", "gerekli", "yapilmali", "durumda", "mevcut"
    };

    public static double Benzerlik(string? a, string? b)
    {
        var ka = Kelimeler(a);
        var kb = Kelimeler(b);
        if (ka.Count == 0 || kb.Count == 0) return 0;

        var kokA = ka.Select(k => k.Length > 5 ? k[..5] : k).ToHashSet(StringComparer.Ordinal);
        var kokB = kb.Select(k => k.Length > 5 ? k[..5] : k).ToHashSet(StringComparer.Ordinal);

        return 0.5 * Jaccard(kokA, kokB) + 0.5 * Jaccard(Ucluler(ka), Ucluler(kb));
    }

    private static List<string> Kelimeler(string? metin) =>
        TurkceMetin.Kelimeler(TurkceMetin.Normallestir(metin))
            .Where(k => k.Length > 2 && !DurakKelimeler.Contains(k))
            .ToList();

    private static HashSet<string> Ucluler(List<string> kelimeler)
    {
        var s = " " + string.Join(' ', kelimeler) + " ";
        var kume = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 3 <= s.Length; i++) kume.Add(s.Substring(i, 3));
        return kume;
    }

    private static double Jaccard(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        var kesisim = a.Count(b.Contains);
        return (double)kesisim / (a.Count + b.Count - kesisim);
    }
}

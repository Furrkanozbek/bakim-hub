using System.Globalization;
using System.Text;

namespace BYTakip.Core.Metinler;

/// <summary>
/// Türkçe metin normalleştirme. OpenWork teknisyen notları çoğunlukla Türkçe karaktersiz
/// ("Bicak ayar civatalarinin") yazıldığından, karşılaştırmalar ve YZ özellikleri için
/// tüm metinler aynı forma indirgenir: küçük harf, ı/i/İ/I → i, ş → s, ğ → g, ü → u, ö → o, ç → c,
/// harf/rakam dışı karakterler → boşluk.
/// </summary>
public static class TurkceMetin
{
    public static string Normallestir(string? metin)
    {
        if (string.IsNullOrWhiteSpace(metin)) return "";

        var sb = new StringBuilder(metin.Length);
        foreach (var ch in metin)
        {
            var c = ch switch
            {
                'İ' or 'I' or 'ı' => 'i',
                'Ş' or 'ş' => 's',
                'Ğ' or 'ğ' => 'g',
                'Ü' or 'ü' => 'u',
                'Ö' or 'ö' => 'o',
                'Ç' or 'ç' => 'c',
                _ => ch
            };
            sb.Append(c);
        }

        // Kalan aksanları (â, î, û ...) temizle
        var ayrik = sb.ToString().Normalize(NormalizationForm.FormD);
        var sonuc = new StringBuilder(ayrik.Length);
        var oncekiBosluk = true;
        foreach (var ch in ayrik)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch))
            {
                sonuc.Append(char.ToLowerInvariant(ch));
                oncekiBosluk = false;
            }
            else if (!oncekiBosluk)
            {
                sonuc.Append(' ');
                oncekiBosluk = true;
            }
        }
        return sonuc.ToString().TrimEnd();
    }

    public static string[] Kelimeler(string normalMetin) =>
        normalMetin.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static readonly HashSet<string> Olumsuzlayicilar = new(StringComparer.Ordinal)
    {
        "yok", "yoktur", "degil", "degildir", "bulunmamakta", "bulunmuyor", "gorulmedi", "rastlanmadi"
    };

    /// <summary>
    /// Normalleştirilmiş kelime dizisinde kalıbı arar. Tek kelimelik kalıplar kelime başı (kök) eşleşmesidir:
    /// "kaca" → "kacak", "kacagi", "kacaklar". Çok kelimelik kalıplarda her kelime ardışık ve kök eşleşmelidir:
    /// "seviye dusuk" → "seviyesi dusuk".
    /// tamKelime = true ise kök eşleşmesi yerine birebir kelime eşleşmesi aranır ("acil" ≠ "acilmiyor").
    /// Kalıptan sonraki iki kelime içinde "yok / değil" geçiyorsa eşleşme sayılmaz ("kaçak yok").
    /// </summary>
    public static bool KalipIceriyor(string[] kelimeler, string normalKalip, bool tamKelime = false)
    {
        if (string.IsNullOrEmpty(normalKalip) || kelimeler.Length == 0) return false;
        var kalipKelimeleri = Kelimeler(normalKalip);
        if (kalipKelimeleri.Length == 0) return false;

        for (var i = 0; i + kalipKelimeleri.Length <= kelimeler.Length; i++)
        {
            var eslesti = true;
            for (var j = 0; j < kalipKelimeleri.Length; j++)
            {
                var uyuyor = tamKelime
                    ? kelimeler[i + j] == kalipKelimeleri[j]
                    : kelimeler[i + j].StartsWith(kalipKelimeleri[j], StringComparison.Ordinal);
                if (!uyuyor)
                {
                    eslesti = false;
                    break;
                }
            }
            if (!eslesti) continue;

            var son = i + kalipKelimeleri.Length;
            var olumsuz = false;
            for (var t = son; t < Math.Min(son + 2, kelimeler.Length); t++)
            {
                if (Olumsuzlayicilar.Contains(kelimeler[t])) { olumsuz = true; break; }
            }
            if (!olumsuz) return true;
        }
        return false;
    }

    /// <summary>Görüntüleme için fazla boşlukları ve satır sonlarını tek boşluğa indirger.</summary>
    public static string? Temizle(string? metin)
    {
        if (string.IsNullOrWhiteSpace(metin)) return null;
        var t = string.Join(' ', metin.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length == 0 ? null : t;
    }
}

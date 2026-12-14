using System.Text.RegularExpressions;

namespace BYTakip.Core.OpenWork;

/// <summary>"BANBURY 8", "BY08", "By 8", "Banbury-8" → "BY8".</summary>
public static partial class MakinaKodu
{
    public const string GenelBanbury = "BY-Genel";

    [GeneratedRegex(@"(?:BANBURY|BY)\s*[-_]?\s*0*(\d{1,2})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BanburyRegex();

    public static string? Normallestir(string? metin)
    {
        if (string.IsNullOrWhiteSpace(metin)) return null;
        var m = BanburyRegex().Match(metin);
        return m.Success ? "BY" + int.Parse(m.Groups[1].Value) : null;
    }

    public static bool BanburyMi(string? kod) =>
        kod is not null && (kod == GenelBanbury || BanburyRegex().IsMatch(kod));

    /// <summary>Sıralama için: BY1 &lt; BY2 &lt; ... &lt; BY10; diğerleri sonda.</summary>
    public static int SiraNo(string? kod)
    {
        var n = Normallestir(kod);
        return n is null ? 999 : int.Parse(n.AsSpan(2));
    }
}

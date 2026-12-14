using System.Text.RegularExpressions;

namespace BYTakip.Core.OpenWork;

public sealed record OpenWorkAciklamaBilgisi(
    string? Sonuc,
    string? Kategori,
    string? KontrolSorusu,
    int? UstWoKodu,
    string? Tetikleyen,
    string? Makina,
    string? Sicil,
    string? TeknisyenNotu);

/// <summary>
/// OpenWork kontrol listesi iş emri açıklamasını parçalarına ayırır. Örnek:
/// <code>
/// Inspection "Arızalı": Stockfeeder Kontrolleri - Bıçak ayar cıvataları sağlam mı ?
/// Follow on work order for "WO 437" (triggered by SM116) for BY01 by 47060306.
/// Technician notes: Bicak ayar civatalarinin bazilari kesik ve bazilari yamuk
/// </code>
/// Serbest metinli iş emirlerinde (ör. "Fascia sehpa ... yağ kaçağı") yalnızca KontrolSorusu boş kalır.
/// </summary>
public static partial class OpenWorkAciklamaAyristirici
{
    [GeneratedRegex(@"^Inspection\s+""(?<sonuc>[^""]*)""\s*:\s*(?<govde>.*)$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex InspectionRegex();

    [GeneratedRegex(@"Follow on work order for\s*(?:""\s*WO\s*(?<ust>\d+)\s*"")?\s*(?:\(\s*triggered by\s+(?<tetik>[^)]*)\))?\s*(?:for\s+(?<makina>\S+))?\s*(?:by\s+(?<sicil>[^\s.]+))?\.?", RegexOptions.IgnoreCase)]
    private static partial Regex TakipRegex();

    [GeneratedRegex(@"Technician notes\s*:\s*(?<not>.*)$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NotRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex BoslukRegex();

    public static OpenWorkAciklamaBilgisi Ayristir(string? aciklama)
    {
        var metin = BoslukRegex().Replace(aciklama ?? "", " ").Trim();
        if (metin.Length == 0) return new(null, null, null, null, null, null, null, null);

        string? teknisyenNotu = null;
        var notEslesme = NotRegex().Match(metin);
        if (notEslesme.Success)
        {
            teknisyenNotu = Bos(notEslesme.Groups["not"].Value);
            metin = metin[..notEslesme.Index].Trim();
        }

        int? ust = null;
        string? tetik = null, makina = null, sicil = null;
        var takip = TakipRegex().Match(metin);
        if (takip.Success)
        {
            if (takip.Groups["ust"].Success) ust = int.Parse(takip.Groups["ust"].Value);
            tetik = Bos(takip.Groups["tetik"].Value);
            makina = MakinaKodu.Normallestir(takip.Groups["makina"].Value);
            sicil = Bos(takip.Groups["sicil"].Value);
            metin = metin[..takip.Index].Trim();
        }

        var insp = InspectionRegex().Match(metin);
        if (!insp.Success)
        {
            // Serbest metinli iş emri
            return new(null, null, null, ust, tetik, makina ?? MakinaKodu.Normallestir(metin), sicil, teknisyenNotu);
        }

        var sonuc = Bos(insp.Groups["sonuc"].Value);
        var govde = insp.Groups["govde"].Value.Trim();
        string? kategori = null;
        string? soru = govde;
        var ayrac = govde.IndexOf(" - ", StringComparison.Ordinal);
        if (ayrac > 0)
        {
            kategori = Bos(govde[..ayrac]);
            soru = Bos(govde[(ayrac + 3)..]);
        }

        return new(sonuc, kategori, Bos(soru), ust, tetik, makina, sicil, teknisyenNotu);
    }

    private static string? Bos(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return s.Trim();
    }
}

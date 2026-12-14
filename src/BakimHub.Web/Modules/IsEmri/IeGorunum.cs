using System.Globalization;
using BakimHub.Web.Services.IsEmri;
using BYTakip.Core.Metinler;

namespace BakimHub.Web.Modules.IsEmri;

/// <summary>Modül ekranlarında ortak görünüm yardımcıları.</summary>
public static class IeGorunum
{
    private static readonly CultureInfo Tr = new("tr-TR");

    public static string TurSinifi(string? turAdi)
    {
        var n = TurkceMetin.Normallestir(turAdi);
        return n.StartsWith("muayene", StringComparison.Ordinal) ? "tur-muayene"
            : n.StartsWith("metin", StringComparison.Ordinal) ? "tur-metin"
            : n.StartsWith("sayac", StringComparison.Ordinal) ? "tur-sayac"
            : "tur-genel";
    }

    public static string TurIkonu(string? turAdi) => TurSinifi(turAdi) switch
    {
        "tur-muayene" => MudBlazor.Icons.Material.Outlined.FactCheck,
        "tur-metin" => MudBlazor.Icons.Material.Outlined.Notes,
        "tur-sayac" => MudBlazor.Icons.Material.Outlined.Speed,
        _ => MudBlazor.Icons.Material.Outlined.Build
    };

    /// <summary>Fiix'e gidecek saat: 15 → "0,25".</summary>
    public static string Saat(int dakika) => FiixIsEmriServisi.DakikadanSaate(dakika).ToString("0.00", Tr);

    /// <summary>Okunur süre: 45 → "45 dk", 90 → "1 sa 30 dk".</summary>
    public static string Sure(int dakika)
        => dakika < 60 ? $"{dakika} dk" : dakika % 60 == 0 ? $"{dakika / 60} sa" : $"{dakika / 60} sa {dakika % 60} dk";

    /// <summary>Selamlama için ilk ad ("Muhammet Furkan Özbek" → "Muhammet"; "Özbek Furkan, TR" → "Furkan").</summary>
    public static string? IlkAd(string? adSoyad)
    {
        if (string.IsNullOrWhiteSpace(adSoyad)) return null;
        var s = adSoyad.Trim();
        var virgul = s.IndexOf(',');
        var parcalar = (virgul > 0 ? s[..virgul] : s).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parcalar.Length == 0 || s.Contains('@')) return null;
        return virgul > 0 && parcalar.Length > 1 ? parcalar[1] : parcalar[0];
    }

    public static string Kisa(string? s, int max) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max] + "…";
}

using BakimHub.Web.Services.FiveWhy;

namespace BakimHub.Web.Modules.FiveWhy;

/// <summary>5 Why Analiz ekranlarında ortak metin ve biçimler.</summary>
public static class FwGorunum
{
    public static string DurumMetni(AnalizDurumu d) => d switch
    {
        AnalizDurumu.Bekliyor => "Bekliyor",
        AnalizDurumu.Taslak => "Taslak",
        AnalizDurumu.Tamamlandi => "Tamamlandı",
        AnalizDurumu.GerekYok => "Analiz gerekmez",
        _ => d.ToString()
    };

    /// <summary>Durum çizgisinin rengi (marka: eğik renkli çizgi + metin).</summary>
    public static string DurumRengi(AnalizDurumu d) => d switch
    {
        AnalizDurumu.Bekliyor => "#E94B5B",
        AnalizDurumu.Taslak => "#5790D3",
        AnalizDurumu.Tamamlandi => "#3DB28C",
        _ => "#9095AC"
    };

    public static string Sure(int dakika)
    {
        if (dakika < 60) return $"{dakika} dk";
        var s = dakika / 60;
        var d = dakika % 60;
        return d == 0 ? $"{s} sa" : $"{s} sa {d} dk";
    }

    public static string Tarih(DateTime? t) => t is null ? "—" : t.Value.ToString("dd.MM.yyyy HH:mm");

    public static string Kisa(string? s, int n) => string.IsNullOrWhiteSpace(s) ? "—" : s.Length <= n ? s : s[..n].TrimEnd() + "…";
}

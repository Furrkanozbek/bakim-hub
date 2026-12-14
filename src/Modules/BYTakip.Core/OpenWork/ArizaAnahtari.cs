using System.Globalization;
using BYTakip.Core.Metinler;

namespace BYTakip.Core.OpenWork;

/// <summary>
/// Bir OpenWork arıza bildiriminin rapordan bağımsız kimliği.
/// Kontrol listesinden doğan bildirimlerde: makina + tetikleyen kontrol iş emri + kontrol maddesi
/// ("BY6|WO806|silindir yuzeyleri saglam mi"). Bu üçlü bir arızayı tek başına belirler; hem
/// "Open Work Order" hem "Düzeltici Bakım" raporunda aynı çıkar.
/// Diğerlerinde: makina + başlangıç zamanı (dakika) + açıklamanın başı.
/// </summary>
public static class ArizaAnahtari
{
    public static string Olustur(string makina, int? ustWoKodu, string? kontrolSorusu, DateTime? baslangic, string? aciklama)
    {
        var m = (makina ?? "").Trim().ToUpperInvariant();
        var soru = TurkceMetin.Normallestir(kontrolSorusu);
        if (ustWoKodu is { } u && soru.Length > 0)
            return $"{m}|WO{u}|{soru}";

        var zaman = baslangic?.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) ?? "";
        var metin = TurkceMetin.Normallestir(kontrolSorusu ?? aciklama);
        if (metin.Length > 120) metin = metin[..120];
        return $"{m}|{zaman}|{metin}";
    }

    /// <summary>Aynı makinadaki aynı kontrol maddesi için anahtar (farklı kontrol turlarını birleştirmek için).</summary>
    public static string KontrolMaddesi(string makina, string? kontrolSorusu, string? aciklama)
    {
        var metin = TurkceMetin.Normallestir(kontrolSorusu ?? aciklama);
        if (kontrolSorusu is null && metin.Length > 80) metin = metin[..80];
        return (makina ?? "").Trim().ToUpperInvariant() + "|" + metin;
    }
}

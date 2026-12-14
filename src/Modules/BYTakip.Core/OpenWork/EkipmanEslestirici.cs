using BYTakip.Core.Metinler;

namespace BYTakip.Core.OpenWork;

/// <summary>
/// OpenWork kontrol listesi kategorisi + sorusunu Bakım Takip listesindeki "Ekipman / Bölüm" ve "Tip" değerlerine eşler.
/// Önce soruya özel kurallar, sonra kategori kuralları denenir. Eşleşme yoksa kategori adı olduğu gibi kullanılır.
/// </summary>
public static class EkipmanEslestirici
{
    private sealed record Kural(string[] Kaliplar, string Ekipman, string Disiplin);

    private static readonly Kural[] SoruKurallari =
    {
        new(new[] { "batchoff", "batch off", "yonca" }, "Robot / Batch-off", "Mekanik"),
        new(new[] { "drop door", "dropdoor", "yukleme kapa", "davlumbaz", "surgu" }, "Drop Door / Yükleme Kapak", "Mekanik"),
        new(new[] { "guancet", "guanceta", "silindir yuzey" }, "Sheeter / Dual Mill", "Mekanik"),
        new(new[] { "motor fan", "pano kapi" }, "Elektrik Pano / Emniyet", "Elektrik"),
        new(new[] { "toplama isik perde", "mal katlandi", "bankel" }, "Robot / Batch-off", "Elektrik"),
    };

    private static readonly Kural[] KategoriKurallari =
    {
        new(new[] { "stockfeeder", "stock feeder" }, "Stockfeeder", "Mekanik"),
        new(new[] { "hidrolik", "anelli" }, "Hidrolik Ünite / Anelli", "Mekanik"),
        new(new[] { "konveyor", "batch off" }, "Konveyör / Tel Bant", "Mekanik"),
        new(new[] { "pnomatik", "pnoumatik" }, "Pnömatik Sistem", "Mekanik"),
        new(new[] { "nero", "silika" }, "Nero / Silika", "Mekanik"),
        new(new[] { "tde", "open mill" }, "Sheeter / Dual Mill", "Mekanik"),
        new(new[] { "drop door", "yukleme kapa", "baski piston" }, "Drop Door / Yükleme Kapak", "Mekanik"),
        new(new[] { "termoregulasyon", "termo regulasyon" }, "Termoregülasyon", "Mekanik"),
        new(new[] { "mixer", "sanziman" }, "Mixer / Şanzıman / Motorlar", "Mekanik"),
        new(new[] { "elektrik pano", "sigorta", "bypass" }, "Elektrik Pano / Emniyet", "Elektrik"),
        new(new[] { "guvenlik", "emniyet" }, "Elektrik Pano / Emniyet", "Elektrik"),
        new(new[] { "sensor" }, "Robot / Batch-off", "Elektrik"),
        new(new[] { "kamera" }, "Kamera / Toplama", "Otomasyon"),
    };

    public static (string? Ekipman, string? Disiplin) Esle(string? kategori, string? soru)
    {
        var soruKelimeleri = TurkceMetin.Kelimeler(TurkceMetin.Normallestir(soru));
        foreach (var k in SoruKurallari)
            if (k.Kaliplar.Any(p => TurkceMetin.KalipIceriyor(soruKelimeleri, p)))
                return (k.Ekipman, k.Disiplin);

        var katKelimeleri = TurkceMetin.Kelimeler(TurkceMetin.Normallestir(kategori));
        foreach (var k in KategoriKurallari)
            if (k.Kaliplar.Any(p => TurkceMetin.KalipIceriyor(katKelimeleri, p)))
                return (k.Ekipman, k.Disiplin);

        // Serbest metinli iş emirleri için soru metninde kategori kurallarını da dene
        foreach (var k in KategoriKurallari)
            if (k.Kaliplar.Any(p => TurkceMetin.KalipIceriyor(soruKelimeleri, p)))
                return (k.Ekipman, k.Disiplin);

        return (TurkceMetin.Temizle(kategori), null);
    }
}

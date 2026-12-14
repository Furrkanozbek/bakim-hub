using BYTakip.Core.Metinler;
using BYTakip.Core.Varliklar;

namespace BYTakip.Infrastructure.IceAktarma;

public sealed class BakimTakipSatiri
{
    public KayitKaynagi Kaynak { get; set; }
    public int? No { get; set; }
    public string? Makina { get; set; }
    public DateTime? TespitTarihi { get; set; }
    public string? Tip { get; set; }
    public string? Ekipman { get; set; }
    public string? IsAdi { get; set; }
    public string? Aciklama { get; set; }
    public string? IsTipi { get; set; }
    public string? Oncelik { get; set; }
    public string? BeyazYaka { get; set; }
    public string? MaviYaka { get; set; }
    public int? KisiSayisi { get; set; }
    public double? TahminiSure { get; set; }
    public string? YedekParca { get; set; }
    public DateTime? Termin { get; set; }
    public DateTime? TamamlanmaTarihi { get; set; }
    public string? TerminDurumu { get; set; }
    public string? Not { get; set; }
    public string? Tamamlandi { get; set; }
    public string? Durus { get; set; }
}

public sealed class BakimTakipDosyasi
{
    public List<BakimTakipSatiri> Satirlar { get; } = new();
    /// <summary>Listeler sayfası: liste adı → değerler.</summary>
    public Dictionary<string, List<string>> Listeler { get; } = new();
    public List<string> Makinalar { get; } = new();
    public List<string> Uyarilar { get; } = new();
}

/// <summary>
/// "BY - BAKIM TAKİP LİSTESİ.xlsx" dosyasını okur: "Bakım" ve "İmalat" sayfaları (aynı sütun düzeni) ile "Listeler" sayfası.
/// Başlık satırı ve sütun yerleri başlık metinlerinden bulunur; sütun sırası değişse de çalışır.
/// </summary>
public static class BakimTakipOkuyucu
{
    public static BakimTakipDosyasi Oku(Stream akis)
    {
        var dosya = new BakimTakipDosyasi();
        var sayfalar = ExcelYardimci.Oku(akis);

        foreach (var sayfa in sayfalar)
        {
            var ad = TurkceMetin.Normallestir(sayfa.Ad);
            if (ad.StartsWith("bakim")) KayitSayfasiOku(sayfa, KayitKaynagi.Bakim, dosya);
            else if (ad.StartsWith("imalat") || ad.StartsWith("uretim")) KayitSayfasiOku(sayfa, KayitKaynagi.Imalat, dosya);
            else if (ad.StartsWith("liste")) ListelerOku(sayfa, dosya);
        }

        if (dosya.Satirlar.Count == 0)
            throw new InvalidDataException("Dosyada 'Bakım' veya 'İmalat' sayfasında okunabilir kayıt bulunamadı.");
        return dosya;
    }

    private static void KayitSayfasiOku(ExcelSayfasi sayfa, KayitKaynagi kaynak, BakimTakipDosyasi dosya)
    {
        Dictionary<string, int>? kol = null;
        var baslikSirasi = -1;
        for (var sira = 0; sira < sayfa.Satirlar.Count; sira++)
        {
            var satir = sayfa.Satirlar[sira];
            if (kol is null)
            {
                var basliklar = satir.Select(h => TurkceMetin.Normallestir(ExcelYardimci.Metin(h))).ToArray();
                if (basliklar.Contains("makina") && basliklar.Any(b => b.StartsWith("is adi")))
                {
                    kol = KolonHaritasi(basliklar);
                    baslikSirasi = sira;
                }
                continue;
            }

            object? H(string anahtar) => kol!.TryGetValue(anahtar, out var i) ? ExcelYardimci.Hucre(satir, i) : null;

            var isAdi = ExcelYardimci.Metin(H("isadi"));
            var aciklama = ExcelYardimci.Metin(H("aciklama"));
            var makina = ExcelYardimci.Metin(H("makina"));
            if (makina is null || isAdi is null && aciklama is null) continue;

            dosya.Satirlar.Add(new BakimTakipSatiri
            {
                Kaynak = kaynak,
                // "No" sütunu =EĞER(F="";"";SATIR()-3) formülüdür; İş Adı boş satırlarda boş kalır.
                // Bu satırları da tekil tanımak için formülün vereceği değer (başlıktan itibaren satır sırası) kullanılır.
                No = ExcelYardimci.Tamsayi(H("no")) ?? sira - baslikSirasi,
                Makina = makina,
                TespitTarihi = ExcelYardimci.Tarih(H("tespit")),
                Tip = ExcelYardimci.Metin(H("tip")),
                Ekipman = ExcelYardimci.Metin(H("ekipman")),
                IsAdi = isAdi,
                Aciklama = aciklama,
                IsTipi = ExcelYardimci.Metin(H("istipi")),
                Oncelik = ExcelYardimci.Metin(H("oncelik")),
                BeyazYaka = ExcelYardimci.Metin(H("beyaz")),
                MaviYaka = ExcelYardimci.Metin(H("mavi")),
                KisiSayisi = ExcelYardimci.Tamsayi(H("kisi")),
                TahminiSure = ExcelYardimci.Sayi(H("sure")),
                YedekParca = ExcelYardimci.Metin(H("yedek")),
                Termin = ExcelYardimci.Tarih(H("termin")),
                TamamlanmaTarihi = ExcelYardimci.Tarih(H("tamamlanmatarihi")),
                TerminDurumu = ExcelYardimci.Metin(H("termindurumu")),
                Not = ExcelYardimci.Metin(H("not")),
                Tamamlandi = ExcelYardimci.Metin(H("tamamlandi")),
                Durus = ExcelYardimci.Metin(H("durus")),
            });
        }

        if (kol is null)
            dosya.Uyarilar.Add($"'{sayfa.Ad}' sayfasında başlık satırı (Makina, İş Adı ...) bulunamadı.");
    }

    internal static Dictionary<string, int> KolonHaritasi(string[] basliklar)
    {
        var k = new Dictionary<string, int>();
        void Ekle(string anahtar, int i) { if (!k.ContainsKey(anahtar)) k[anahtar] = i; }

        for (var i = 0; i < basliklar.Length; i++)
        {
            var b = basliklar[i];
            if (b.Length == 0) continue;
            if (b is "no" or "sira" or "sira no") Ekle("no", i);
            else if (b.StartsWith("makina") || b.StartsWith("makine")) Ekle("makina", i);
            else if (b.StartsWith("tespit")) Ekle("tespit", i);
            else if (b is "tip" or "disiplin") Ekle("tip", i);
            else if (b.StartsWith("ekipman")) Ekle("ekipman", i);
            else if (b.StartsWith("is adi")) Ekle("isadi", i);
            else if (b.StartsWith("aciklama")) Ekle("aciklama", i);
            else if (b.StartsWith("is tipi")) Ekle("istipi", i);
            else if (b.StartsWith("oncelik")) Ekle("oncelik", i);
            else if (b.Contains("beyaz")) Ekle("beyaz", i);
            else if (b.Contains("mavi")) Ekle("mavi", i);
            else if (b.StartsWith("kisi")) Ekle("kisi", i);
            else if (b.StartsWith("tahmini")) Ekle("sure", i);
            else if (b.StartsWith("yedek")) Ekle("yedek", i);
            else if (b == "termin") Ekle("termin", i);
            else if (b.StartsWith("tamamlanma")) Ekle("tamamlanmatarihi", i);
            else if (b.StartsWith("termin durum")) Ekle("termindurumu", i);
            else if (b is "not" or "notlar" or "aciklama not") Ekle("not", i);
            else if (b.StartsWith("tamamlandi")) Ekle("tamamlandi", i);
            else if (b.StartsWith("durus")) Ekle("durus", i);
        }
        return k;
    }

    private static void ListelerOku(ExcelSayfasi sayfa, BakimTakipDosyasi dosya)
    {
        if (sayfa.Satirlar.Count == 0) return;
        var baslikSatiri = sayfa.Satirlar[0].Select(h => TurkceMetin.Normallestir(ExcelYardimci.Metin(h))).ToArray();
        var esleme = new Dictionary<int, string>();
        var makinaKolonu = -1;
        for (var i = 0; i < baslikSatiri.Length; i++)
        {
            var b = baslikSatiri[i];
            if (b.StartsWith("makina")) makinaKolonu = i;
            else if (b.Contains("beyaz")) esleme[i] = ListeAdlari.BeyazYaka;
            else if (b.Contains("mavi")) esleme[i] = ListeAdlari.MaviYaka;
            else if (b.StartsWith("disiplin")) esleme[i] = ListeAdlari.Disiplin;
            else if (b.StartsWith("ekipman")) esleme[i] = ListeAdlari.Ekipman;
            else if (b.StartsWith("is tipi")) esleme[i] = ListeAdlari.IsTipi;
            else if (b.StartsWith("parca") || b.StartsWith("yedek")) esleme[i] = ListeAdlari.YedekParca;
            else if (b.StartsWith("durus")) esleme[i] = ListeAdlari.Durus;
        }

        foreach (var satir in sayfa.Satirlar.Skip(1))
        {
            if (makinaKolonu >= 0 && ExcelYardimci.Metin(ExcelYardimci.Hucre(satir, makinaKolonu)) is { } m)
                dosya.Makinalar.Add(m);
            foreach (var (kolon, liste) in esleme)
            {
                var deger = ExcelYardimci.Metin(ExcelYardimci.Hucre(satir, kolon));
                if (deger is null) continue;
                if (!dosya.Listeler.TryGetValue(liste, out var l)) dosya.Listeler[liste] = l = new List<string>();
                if (!l.Contains(deger)) l.Add(deger);
            }
        }
    }
}

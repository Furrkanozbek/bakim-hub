using BYTakip.Core.Metinler;

namespace BYTakip.Infrastructure.IceAktarma;

/// <summary>
/// OpenWork "Banbury Düzeltici Bakım Raporu"nu (JasperReports .xls) okur. Sütunlar:
/// Makine · Duruş Tipi · Description 1 · Arıza Başlangıcı · Arıza Bitişi · Bakımcı · Tamamlama Notu.
/// Bu raporda iş emri numarası yoktur; her satır bir arıza bildirimidir. Açıklama, OpenWork raporundaki
/// kontrol listesi açıklamasıyla aynı biçimdedir ("Inspection "Arızalı": ... Follow on work order for "WO 806" ...").
/// Sayfa sonunda bölünen satırlar (Makine hücresi boş, açıklama dolu) bir önceki satıra eklenir.
/// </summary>
public static class DuzelticiBakimRaporOkuyucu
{
    /// <summary>Başlık satırında "Makine" ve "Arıza Başlangıcı" varsa bu rapordur.</summary>
    public static bool Tanir(IEnumerable<ExcelSayfasi> sayfalar) =>
        sayfalar.Any(s => s.Satirlar.Take(400).Any(r => BaslikSatiriMi(r)));

    private static bool BaslikSatiriMi(object?[] satir)
    {
        var n = satir.Select(h => TurkceMetin.Normallestir(ExcelYardimci.Metin(h))).ToArray();
        return n.Any(h => h is "makine" or "makina") && n.Any(h => h.StartsWith("ariza baslangic"));
    }

    public static OpenWorkRaporu Oku(List<ExcelSayfasi> sayfalar)
    {
        var rapor = new OpenWorkRaporu { Tur = RaporTuru.DuzelticiBakim };
        var baslikBulundu = false;

        foreach (var sayfa in sayfalar)
        {
            Dictionary<string, int>? kol = null;
            OpenWorkSatiri? son = null;

            foreach (var satir in sayfa.Satirlar)
            {
                var hucreler = satir.Select(ExcelYardimci.Metin).ToArray();
                if (hucreler.All(h => h is null)) continue;
                if (RaporParametreleri.SayfaAltligiMi(hucreler)) continue;

                if (BaslikSatiriMi(satir))
                {
                    kol = KolonHaritasi(hucreler);
                    baslikBulundu = true;
                    continue;
                }
                if (kol is null)
                {
                    RaporParametreleri.Oku(hucreler, satir, rapor);
                    continue;
                }

                object? H(string ad) => kol!.TryGetValue(ad, out var i) ? ExcelYardimci.Hucre(satir, i) : null;

                var makine = ExcelYardimci.Metin(H("makine"));
                var aciklama = ExcelYardimci.Metin(H("aciklama"));
                var bitis = ExcelYardimci.Tarih(H("bitis"));
                var bakimci = ExcelYardimci.Metin(H("bakimci"));
                var not = ExcelYardimci.Metin(H("not"));

                if (makine is null)
                {
                    // Sayfa sonunda bölünmüş satırın devamı
                    if (son is null) continue;
                    if (aciklama is not null) son.Aciklama = OpenWorkRaporOkuyucu.BirlesikMetin(son.Aciklama, aciklama);
                    son.ArizaBitisi ??= bitis;
                    son.Bakimci ??= bakimci;
                    son.TamamlamaNotu = son.TamamlamaNotu is null ? not : not is null ? son.TamamlamaNotu : son.TamamlamaNotu + " " + not;
                    continue;
                }
                var baslangic = ExcelYardimci.Tarih(H("baslangic"));
                if (aciklama is null && baslangic is null)
                {
                    RaporParametreleri.Oku(hucreler, satir, rapor);
                    continue;
                }

                son = new OpenWorkSatiri
                {
                    VarlikAlani = makine,
                    Tip = ExcelYardimci.Metin(H("durus")),
                    Aciklama = aciklama ?? "",
                    OlusturmaTarihi = baslangic,
                    ArizaBitisi = bitis,
                    Bakimci = bakimci,
                    TamamlamaNotu = not,
                    Durum = bitis.HasValue ? "Closed" : "Open",
                };
                rapor.IsEmirleri.Add(son);
            }
        }

        if (!baslikBulundu)
            throw new InvalidDataException("Dosya bir 'Banbury Düzeltici Bakım Raporu' gibi görünmüyor (\"Makine / Arıza Başlangıcı\" başlığı bulunamadı).");
        return rapor;
    }

    private static Dictionary<string, int> KolonHaritasi(string?[] hucreler)
    {
        var k = new Dictionary<string, int>();
        for (var i = 0; i < hucreler.Length; i++)
        {
            var b = TurkceMetin.Normallestir(hucreler[i]);
            if (b.Length == 0) continue;
            string? ad =
                b is "makine" or "makina" ? "makine" :
                b.StartsWith("durus") ? "durus" :
                b.StartsWith("description") || b.StartsWith("aciklama") ? "aciklama" :
                b.StartsWith("ariza baslangic") ? "baslangic" :
                b.StartsWith("ariza bitis") ? "bitis" :
                b.StartsWith("bakimci") || b.StartsWith("teknisyen") ? "bakimci" :
                b.StartsWith("tamamlama") ? "not" :
                null;
            if (ad is not null && !k.ContainsKey(ad)) k[ad] = i;
        }
        return k;
    }
}

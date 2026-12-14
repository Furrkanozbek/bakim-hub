using BYTakip.Core.Varliklar;
using Microsoft.EntityFrameworkCore;

namespace BYTakip.Infrastructure.Veri;

/// <summary>Boş veritabanına Banbury makinalarını ve "Listeler" sayfasındaki varsayılan değerleri ekler.</summary>
public static class VeriTohumlayici
{
    private static readonly Dictionary<string, string[]> VarsayilanListeler = new()
    {
        [ListeAdlari.Disiplin] = new[] { "Mekanik", "Elektrik", "Otomasyon", "Proses", "Yardımcı Tesis" },
        [ListeAdlari.Ekipman] = new[]
        {
            "Stockfeeder", "Hidrolik Ünite / Anelli", "Pnömatik Sistem", "Drop Door / Yükleme Kapak",
            "Mixer / Şanzıman / Motorlar", "Termoregülasyon", "Yükleme Bandı", "Terazi Bandı", "Sheeter / Dual Mill",
            "Robot / Batch-off", "Konveyör / Tel Bant", "Packer Stecker / Biyel Kolu", "Nero / Silika",
            "Bıçak Öncesi / Sonrası Bantlar", "Elektrik Pano / Emniyet", "Wick Wack Bandı", "Kalender / Vida",
            "Sabunlu Su Sistemi", "Aspirasyon", "Diğer"
        },
        [ListeAdlari.IsTipi] = new[] { "Arıza Onarım", "Parça Değişimi", "Ayar", "Yağlama", "Temizlik", "Kontrol", "İyileştirme", "Emniyet" },
        [ListeAdlari.BeyazYaka] = new[] { "Semih Keskiner", "Berke Karadeniz", "Uğur Akyıldız", "Onur Özkaptan", "Muhammet Polat" },
        [ListeAdlari.MaviYaka] = new[] { "Adem Güleç", "Ersin Atiş", "Faruk Elgin", "Bünyamin İlhan", "Berat Deveci", "Kadir Altın", "Dış Firma" },
        [ListeAdlari.YedekParca] = new[] { "Gerek yok", "Stokta", "Sipariş edilecek", "Sipariş edildi", "Yedek yok" },
        [ListeAdlari.Durus] = new[] { "Evet", "Hayır", "Planlı Duruşta" },
    };

    public static async Task TohumlaAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!await db.Makinalar.AnyAsync(ct))
        {
            for (var i = 1; i <= 9; i++)
                db.Makinalar.Add(new Makina { Kod = $"BY{i}", Ad = $"Banbury {i}", Kritiklik = 3 });
        }

        if (!await db.ListeDegerleri.AnyAsync(ct))
        {
            foreach (var (liste, degerler) in VarsayilanListeler)
                for (var i = 0; i < degerler.Length; i++)
                    db.ListeDegerleri.Add(new ListeDegeri { Liste = liste, Deger = degerler[i], Sira = i + 1 });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Listede olmayan bir değeri sona ekler (içe aktarma sırasında yeni ekipman/personel görülünce).</summary>
    public static void ListeyeEkle(AppDbContext db, HashSet<(string, string)> mevcut, string liste, string? deger)
    {
        if (string.IsNullOrWhiteSpace(deger)) return;
        deger = deger.Trim();
        if (!mevcut.Add((liste, deger))) return;
        var sira = mevcut.Count(m => m.Item1 == liste);
        db.ListeDegerleri.Add(new ListeDegeri { Liste = liste, Deger = deger, Sira = sira });
    }

    public static async Task<HashSet<(string, string)>> MevcutListeAsync(AppDbContext db, CancellationToken ct = default)
    {
        var liste = await db.ListeDegerleri.AsNoTracking().Select(l => new { l.Liste, l.Deger }).ToListAsync(ct);
        return liste.Select(l => (l.Liste, l.Deger)).ToHashSet();
    }
}

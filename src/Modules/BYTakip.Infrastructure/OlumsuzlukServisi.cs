using BYTakip.Core.Metinler;
using BYTakip.Core.OpenWork;
using BYTakip.Core.Varliklar;
using BYTakip.Infrastructure.IceAktarma;
using BYTakip.Infrastructure.Veri;
using BYTakip.Infrastructure.YapayZeka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BYTakip.Infrastructure;

public sealed class OlumsuzlukFiltresi
{
    public string? Makina { get; set; }
    /// <summary>"acik" (varsayılan), "kapali", "tumu", "openwork-kapandi" veya bir OlumsuzlukDurumu adı.</summary>
    public string Durum { get; set; } = "acik";
    /// <summary>YZ önerisine göre: "1".."4" veya "isg".</summary>
    public string? YzOncelik { get; set; }
    public string? Ekipman { get; set; }
    public string? Kaynak { get; set; }
    public string? Sorumlu { get; set; }
    public string? Arama { get; set; }
    /// <summary>"skor" (varsayılan), "tarih", "makina", "termin".</summary>
    public string Siralama { get; set; } = "skor";

    public IEnumerable<Olumsuzluk> Uygula(IEnumerable<Olumsuzluk> kayitlar, DateTime bugun)
    {
        var q = kayitlar;
        if (!string.IsNullOrWhiteSpace(Makina)) q = q.Where(o => o.Makina == Makina);
        if (!string.IsNullOrWhiteSpace(Ekipman)) q = q.Where(o => o.Ekipman == Ekipman);
        if (!string.IsNullOrWhiteSpace(Sorumlu)) q = q.Where(o => o.SorumluBeyazYaka == Sorumlu || o.SorumluMaviYaka == Sorumlu);
        if (Enum.TryParse<KayitKaynagi>(Kaynak, out var kaynak)) q = q.Where(o => o.Kaynak == kaynak);

        q = Durum switch
        {
            "tumu" => q,
            "kapali" => q.Where(o => o.Kapali),
            "openwork-kapandi" => q.Where(o => o.OpenWorkKapandiUyarisi),
            "olasi-tekrar" => q.Where(o => o.OlasiTekrarId.HasValue && !o.Kapali),
            "gecikmis" => q.Where(o => o.TerminGecti(bugun)),
            _ when Enum.TryParse<OlumsuzlukDurumu>(Durum, out var d) => q.Where(o => o.Durum == d),
            _ => q.Where(o => !o.Kapali),
        };

        if (YzOncelik == "isg") q = q.Where(o => o.IsgRiski);
        else if (int.TryParse(YzOncelik, out var s)) q = q.Where(o => (int?)o.YzOncelik == s);

        if (!string.IsNullOrWhiteSpace(Arama))
        {
            var aranan = TurkceMetin.Kelimeler(TurkceMetin.Normallestir(Arama));
            q = q.Where(o =>
            {
                var metin = TurkceMetin.Normallestir(
                    $"{o.Id} {o.Makina} {o.Ekipman} {o.IsAdi} {o.Aciklama} {o.Not} {o.SorumluBeyazYaka} {o.SorumluMaviYaka} " +
                    string.Join(' ', o.IsEmirleri.Select(w => $"{w.WoKodu} {w.UstWoKodu} {w.TeknisyenNotu} {w.Bakimci}")));
                return aranan.All(a => metin.Contains(a, StringComparison.Ordinal));
            });
        }

        return Siralama switch
        {
            "tarih" => q.OrderByDescending(o => o.TespitTarihi ?? DateTime.MinValue).ThenByDescending(o => o.Id),
            "makina" => q.OrderBy(o => MakinaKodu.SiraNo(o.Makina)).ThenByDescending(o => o.YzSkor ?? 0),
            "termin" => q.OrderBy(o => o.Termin ?? DateTime.MaxValue).ThenByDescending(o => o.YzSkor ?? 0),
            _ => q.OrderBy(o => o.Kapali).ThenByDescending(o => o.YzSkor ?? -1).ThenBy(o => o.TespitTarihi ?? DateTime.MaxValue),
        };
    }

    public string SorguMetni()
    {
        var p = new List<string>();
        void Ekle(string ad, string? deger)
        {
            if (!string.IsNullOrWhiteSpace(deger)) p.Add($"{ad}={Uri.EscapeDataString(deger)}");
        }
        Ekle("makina", Makina);
        Ekle("durum", Durum);
        Ekle("yz", YzOncelik);
        Ekle("ekipman", Ekipman);
        Ekle("kaynak", Kaynak);
        Ekle("sorumlu", Sorumlu);
        Ekle("ara", Arama);
        Ekle("sira", Siralama);
        return string.Join('&', p);
    }

    public static OlumsuzlukFiltresi Coz(Func<string, string?> al) => new()
    {
        Makina = al("makina"),
        Durum = al("durum") ?? "acik",
        YzOncelik = al("yz"),
        Ekipman = al("ekipman"),
        Kaynak = al("kaynak"),
        Sorumlu = al("sorumlu"),
        Arama = al("ara"),
        Siralama = al("sira") ?? "skor",
    };
}

/// <summary>Olumsuzluk kayıtları için okuma / kaydetme / birleştirme işlemleri.</summary>
public sealed class OlumsuzlukServisi
{
    private readonly IDbContextFactory<AppDbContext> _dbf;
    private readonly OncelikServisi _oncelik;
    private readonly ILogger<OlumsuzlukServisi> _log;

    public OlumsuzlukServisi(IDbContextFactory<AppDbContext> dbf, OncelikServisi oncelik, ILogger<OlumsuzlukServisi> log)
    {
        _dbf = dbf;
        _oncelik = oncelik;
        _log = log;
    }

    /// <summary>Veri değiştiğinde açık sayfaların yenilenmesi için.</summary>
    public event Action? Degisti;
    public void DegistiBildir() => Degisti?.Invoke();

    public async Task<List<Olumsuzluk>> TumuAsync(CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        return await db.Olumsuzluklar.AsNoTracking().Include(o => o.IsEmirleri).ToListAsync(ct);
    }

    public async Task<Olumsuzluk?> GetirAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        return await db.Olumsuzluklar.AsNoTracking().Include(o => o.IsEmirleri).FirstOrDefaultAsync(o => o.Id == id, ct);
    }

    public async Task<List<Makina>> MakinalarAsync(bool sadeceAktif = true, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var liste = await db.Makinalar.AsNoTracking().Where(m => m.Aktif || !sadeceAktif).ToListAsync(ct);
        return liste.OrderBy(m => MakinaKodu.SiraNo(m.Kod)).ThenBy(m => m.Kod).ToList();
    }

    public async Task<Dictionary<string, List<string>>> ListelerAsync(CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var degerler = await db.ListeDegerleri.AsNoTracking().OrderBy(l => l.Sira).ThenBy(l => l.Deger).ToListAsync(ct);
        return degerler.GroupBy(d => d.Liste).ToDictionary(g => g.Key, g => g.Select(x => x.Deger).ToList());
    }

    /// <summary>Yeni kaydı ekler veya mevcut kaydın alanlarını günceller; YZ skorunu yeniden hesaplar. Kayıt Id'sini döner.</summary>
    public async Task<int> KaydetAsync(Olumsuzluk form, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var simdi = DateTime.Now;
        Olumsuzluk hedef;

        if (form.Id == 0)
        {
            hedef = new Olumsuzluk { Kaynak = KayitKaynagi.Manuel, OlusturmaZamani = simdi };
            AlanlariKopyala(form, hedef);
            db.Olumsuzluklar.Add(hedef);
        }
        else
        {
            hedef = await db.Olumsuzluklar.Include(o => o.IsEmirleri).FirstAsync(o => o.Id == form.Id, ct);
            AlanlariKopyala(form, hedef);
        }

        if (hedef.Durum == OlumsuzlukDurumu.Tamamlandi && hedef.TamamlanmaTarihi is null)
            hedef.TamamlanmaTarihi = DateTime.Today;
        if (hedef.Durum.KapaliMi())
            hedef.OpenWorkKapandiUyarisi = false;
        if (hedef.Oncelik is null)
            hedef.OncelikKaynagi = OncelikKaynagi.Yok;
        hedef.GuncellemeZamani = simdi;

        var kritiklik = await db.Makinalar.Where(m => m.Kod == hedef.Makina).Select(m => (int?)m.Kritiklik).FirstOrDefaultAsync(ct) ?? 3;
        OncelikServisi.Uygula(hedef, _oncelik.Hesapla(hedef, kritiklik, DateTime.Today));

        if (!await db.Makinalar.AnyAsync(m => m.Kod == hedef.Makina, ct))
            db.Makinalar.Add(new Makina { Kod = hedef.Makina, Ad = hedef.Makina });

        await db.SaveChangesAsync(ct);

        // Yeni etiketler biriktiyse modeli arka planda yeniden eğit
        _ = Task.Run(async () =>
        {
            try
            {
                if (await _oncelik.GerekirseEgitAsync()) DegistiBildir();
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Arka plan model eğitimi başarısız");
            }
        });

        DegistiBildir();
        return hedef.Id;
    }

    private static void AlanlariKopyala(Olumsuzluk k, Olumsuzluk h)
    {
        h.Makina = (MakinaKodu.Normallestir(k.Makina) ?? k.Makina ?? "").Trim();
        h.TespitTarihi = k.TespitTarihi?.Date;
        h.Disiplin = Bos(k.Disiplin);
        h.Ekipman = Bos(k.Ekipman);
        h.IsAdi = (k.IsAdi ?? "").Trim();
        h.Aciklama = Bos(k.Aciklama);
        h.IsTipi = Bos(k.IsTipi);
        h.Oncelik = k.Oncelik;
        h.OncelikKaynagi = k.OncelikKaynagi;
        h.SorumluBeyazYaka = Bos(k.SorumluBeyazYaka);
        h.SorumluMaviYaka = Bos(k.SorumluMaviYaka);
        h.KisiSayisi = k.KisiSayisi;
        h.TahminiSureSaat = k.TahminiSureSaat;
        h.YedekParcaDurumu = Bos(k.YedekParcaDurumu);
        h.DurusGereksinimi = Bos(k.DurusGereksinimi);
        h.Termin = k.Termin?.Date;
        h.TamamlanmaTarihi = k.TamamlanmaTarihi?.Date;
        h.Durum = k.Durum;
        h.Not = Bos(k.Not);
    }

    private static string? Bos(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>OpenWork'te kapanan iş emirlerine bağlı olumsuzluğu tamamlandı olarak işaretler.</summary>
    public async Task OpenWorkKapanisiniOnaylaAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var o = await db.Olumsuzluklar.Include(x => x.IsEmirleri).FirstAsync(x => x.Id == id, ct);
        o.Durum = OlumsuzlukDurumu.Tamamlandi;
        o.TamamlanmaTarihi = o.IsEmirleri.Select(w => w.KapanmaTespitZamani).Max()?.Date ?? DateTime.Today;
        o.OpenWorkKapandiUyarisi = false;
        o.GuncellemeZamani = DateTime.Now;
        await db.SaveChangesAsync(ct);
        DegistiBildir();
    }

    /// <summary>Aynı makinadaki açık kayıtlar (birleştirme hedefi olarak).</summary>
    public async Task<List<Olumsuzluk>> BirlestirmeAdaylariAsync(int id, string makina, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        return await db.Olumsuzluklar.AsNoTracking()
            .Where(o => o.Id != id && o.Makina == makina && o.Durum != OlumsuzlukDurumu.Tamamlandi && o.Durum != OlumsuzlukDurumu.Iptal)
            .OrderBy(o => o.Ekipman).ThenBy(o => o.IsAdi)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Kaynak kaydın OpenWork iş emirlerini hedef kayda taşır ve kaynak kaydı "İptal (birleştirildi)" yapar.
    /// Örn. OpenWork'ten otomatik açılan kayıt, Excel'de elle yazılmış aynı olumsuzlukla birleştirilir.
    /// </summary>
    public async Task BirlestirAsync(int kaynakId, int hedefId, CancellationToken ct = default)
    {
        if (kaynakId == hedefId) return;
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var kaynak = await db.Olumsuzluklar.Include(o => o.IsEmirleri).FirstAsync(o => o.Id == kaynakId, ct);
        var hedef = await db.Olumsuzluklar.Include(o => o.IsEmirleri).FirstAsync(o => o.Id == hedefId, ct);

        foreach (var wo in kaynak.IsEmirleri.ToList())
        {
            wo.OlumsuzlukId = hedef.Id;
            wo.Olumsuzluk = hedef;
            hedef.IsEmirleri.Add(wo);
        }
        kaynak.IsEmirleri.Clear();

        if (string.IsNullOrWhiteSpace(hedef.Aciklama) && !string.IsNullOrWhiteSpace(kaynak.Aciklama))
            hedef.Aciklama = kaynak.Aciklama;

        kaynak.Durum = OlumsuzlukDurumu.Iptal;
        kaynak.OpenWorkKapandiUyarisi = false;
        kaynak.OlasiTekrarId = null;
        kaynak.OlasiTekrarSkoru = null;
        if (hedef.OlasiTekrarId == kaynak.Id) { hedef.OlasiTekrarId = null; hedef.OlasiTekrarSkoru = null; }
        foreach (var d in await db.Olumsuzluklar.Where(o => o.OlasiTekrarId == kaynakId && o.Id != hedefId).ToListAsync(ct))
            d.OlasiTekrarId = hedefId;
        kaynak.Not = $"#{hedef.Id} ile birleştirildi. " + kaynak.Not;
        kaynak.GuncellemeZamani = hedef.GuncellemeZamani = DateTime.Now;
        hedef.OpenWorkKapandiUyarisi = !hedef.Durum.KapaliMi() && hedef.IsEmirleri.Count > 0 && hedef.IsEmirleri.All(w => !w.OpenWorkAcik);

        var kritiklik = await db.Makinalar.Where(m => m.Kod == hedef.Makina).Select(m => (int?)m.Kritiklik).FirstOrDefaultAsync(ct) ?? 3;
        OncelikServisi.Uygula(hedef, _oncelik.Hesapla(hedef, kritiklik, DateTime.Today));
        await db.SaveChangesAsync(ct);
        DegistiBildir();
    }

    /// <summary>"Olası tekrar" uyarısını kaldırır (kullanıcı iki kaydın farklı olduğunu onayladı).</summary>
    public async Task OlasiTekrarKapatAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var o = await db.Olumsuzluklar.FirstAsync(x => x.Id == id, ct);
        o.OlasiTekrarId = null;
        o.OlasiTekrarSkoru = null;
        await db.SaveChangesAsync(ct);
        DegistiBildir();
    }

    /// <summary>
    /// Yanlışlıkla aynı olumsuzluğa bağlanmış bir OpenWork bildirimini ayırır ve ondan yeni bir olumsuzluk açar.
    /// Yeni kaydın Id'sini döner.
    /// </summary>
    public async Task<int> IsEmriniAyirAsync(int isEmriId, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var wo = await db.IsEmirleri.Include(w => w.Olumsuzluk).ThenInclude(o => o!.IsEmirleri).FirstAsync(w => w.Id == isEmriId, ct);
        var eski = wo.Olumsuzluk;
        if (eski is not null)
        {
            eski.IsEmirleri.Remove(wo);
            eski.GuncellemeZamani = DateTime.Now;
            eski.OpenWorkKapandiUyarisi = !eski.Durum.KapaliMi() && eski.IsEmirleri.Count > 0 && eski.IsEmirleri.All(w => !w.OpenWorkAcik);
        }
        wo.Olumsuzluk = null;
        wo.OlumsuzlukId = null;

        var (ekipman, disiplin) = OlumsuzlukFabrikasi.Ekipman(wo);
        var yeni = OlumsuzlukFabrikasi.IsEmrinden(wo, ekipman, disiplin);
        if (eski is not null)
        {
            yeni.SorumluBeyazYaka = eski.SorumluBeyazYaka;
            yeni.Not = $"#{eski.Id} kaydından ayrıldı. " + yeni.Not;
        }
        db.Olumsuzluklar.Add(yeni);

        var bugun = DateTime.Today;
        var kritiklik = await db.Makinalar.AsNoTracking().ToDictionaryAsync(m => m.Kod, m => m.Kritiklik, ct);
        OncelikServisi.Uygula(yeni, _oncelik.Hesapla(yeni, kritiklik.GetValueOrDefault(yeni.Makina, 3), bugun));
        if (eski is not null && !eski.Kapali)
            OncelikServisi.Uygula(eski, _oncelik.Hesapla(eski, kritiklik.GetValueOrDefault(eski.Makina, 3), bugun));

        await db.SaveChangesAsync(ct);
        DegistiBildir();
        return yeni.Id;
    }

    // ---- Tanımlar (Makina kritikliği, liste değerleri) ----

    public async Task MakinaKaydetAsync(Makina m, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var h = await db.Makinalar.FirstAsync(x => x.Id == m.Id, ct);
        h.Ad = Bos(m.Ad);
        h.Kritiklik = Math.Clamp(m.Kritiklik, 1, 5);
        h.Aktif = m.Aktif;
        await db.SaveChangesAsync(ct);
    }

    public async Task ListeDegeriEkleAsync(string liste, string deger, CancellationToken ct = default)
    {
        deger = deger.Trim();
        if (deger.Length == 0) return;
        await using var db = await _dbf.CreateDbContextAsync(ct);
        if (await db.ListeDegerleri.AnyAsync(l => l.Liste == liste && l.Deger == deger, ct)) return;
        var sira = await db.ListeDegerleri.Where(l => l.Liste == liste).Select(l => (int?)l.Sira).MaxAsync(ct) ?? 0;
        db.ListeDegerleri.Add(new ListeDegeri { Liste = liste, Deger = deger, Sira = sira + 1 });
        await db.SaveChangesAsync(ct);
    }

    public async Task ListeDegeriSilAsync(string liste, string deger, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var l = await db.ListeDegerleri.FirstOrDefaultAsync(x => x.Liste == liste && x.Deger == deger, ct);
        if (l is null) return;
        db.ListeDegerleri.Remove(l);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<IceAktarmaKaydi>> SonIceAktarmalarAsync(int adet = 20, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        return await db.IceAktarmaKayitlari.AsNoTracking().OrderByDescending(k => k.Id).Take(adet).ToListAsync(ct);
    }

    public async Task<List<ModelEgitimKaydi>> EgitimGecmisiAsync(int adet = 20, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        return await db.ModelEgitimKayitlari.AsNoTracking().OrderByDescending(k => k.Id).Take(adet).ToListAsync(ct);
    }
}

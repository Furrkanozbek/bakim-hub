using BYTakip.Core.Metinler;
using BYTakip.Core.Oncelik;
using BYTakip.Core.Varliklar;
using BYTakip.Infrastructure.Veri;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BYTakip.Infrastructure.YapayZeka;

/// <summary>
/// Olumsuzlukların YZ öncelik skorunu hesaplar ve modeli insan onaylı önceliklerle (Excel geçmişi + kullanıcı kararları) eğitir.
/// </summary>
public sealed class OncelikServisi
{
    private readonly IDbContextFactory<AppDbContext> _dbf;
    private readonly OncelikModeli _model;
    private readonly KuralDeposu _kurallar;
    private readonly BYTakipAyarlari _ayar;
    private readonly ILogger<OncelikServisi> _log;
    private readonly SemaphoreSlim _egitimKilidi = new(1, 1);

    public OncelikServisi(IDbContextFactory<AppDbContext> dbf, OncelikModeli model, KuralDeposu kurallar,
        IOptions<BYTakipAyarlari> ayar, ILogger<OncelikServisi> log)
    {
        _dbf = dbf;
        _model = model;
        _kurallar = kurallar;
        _ayar = ayar.Value;
        _log = log;
    }

    public OncelikModeli Model => _model;
    public KuralDeposu Kurallar => _kurallar;
    public bool EgitimSuruyor => _egitimKilidi.CurrentCount == 0;

    public static string ModelMetni(Olumsuzluk o) =>
        TurkceMetin.Normallestir($"{o.Disiplin} {o.Ekipman} {o.YzMetni()}");

    public OncelikSonucu Hesapla(Olumsuzluk o, int makinaKritikligi, DateTime bugun)
    {
        var ayarlar = _kurallar.Ayarlar;
        var kural = KuralMotoru.Degerlendir(o.YzMetni(), ayarlar);
        var olasiliklar = _model.Tahmin(ModelMetni(o), o.Ekipman, o.Disiplin);
        var tekrar = Math.Max(0, o.IsEmirleri.Count - 1);
        var baglam = new BaglamBilgisi(o.AcikGun(bugun), o.TerminGecti(bugun), tekrar, makinaKritikligi, o.YedekParcaDurumu);
        return OncelikHesaplayici.Hesapla(olasiliklar, kural, baglam, ayarlar);
    }

    public async Task<OncelikSonucu> HesaplaAsync(Olumsuzluk o, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var kritiklik = await db.Makinalar.Where(m => m.Kod == o.Makina).Select(m => (int?)m.Kritiklik).FirstOrDefaultAsync(ct) ?? 3;
        return Hesapla(o, kritiklik, DateTime.Today);
    }

    public static void Uygula(Olumsuzluk o, OncelikSonucu s)
    {
        o.YzSkor = s.Skor;
        o.YzOncelik = s.Seviye;
        o.IsgRiski = s.IsgRiski;
        o.YzGerekce = string.Join('\n', s.Gerekceler);
        o.YzOlasiliklar = s.Olasiliklar is { Count: > 0 } p ? OncelikHesaplayici.OlasilikMetni(p) : null;
        o.YzHesaplamaZamani = DateTime.Now;
    }

    /// <summary>Açık tüm olumsuzlukların skorunu yeniden hesaplar (içe aktarma, eğitim ve kural değişikliğinden sonra).</summary>
    public async Task<int> TumunuYenidenHesaplaAsync(CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var kritiklik = await db.Makinalar.AsNoTracking().ToDictionaryAsync(m => m.Kod, m => m.Kritiklik, ct);
        var acik = await db.Olumsuzluklar
            .Include(o => o.IsEmirleri)
            .Where(o => o.Durum != OlumsuzlukDurumu.Tamamlandi && o.Durum != OlumsuzlukDurumu.Iptal)
            .ToListAsync(ct);

        var bugun = DateTime.Today;
        foreach (var o in acik)
            Uygula(o, Hesapla(o, kritiklik.GetValueOrDefault(o.Makina, 3), bugun));

        await db.SaveChangesAsync(ct);
        return acik.Count;
    }

    public async Task<int> EtiketliKayitSayisiAsync(CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        return await db.Olumsuzluklar.CountAsync(o => o.Oncelik != null && o.OncelikKaynagi != OncelikKaynagi.Yok, ct);
    }

    /// <summary>
    /// Model hiç eğitilmemişse ve yeterli etiket varsa ya da son eğitimden beri yeterince yeni etiket biriktiyse eğitir.
    /// </summary>
    public async Task<bool> GerekirseEgitAsync(CancellationToken ct = default)
    {
        var etiketli = await EtiketliKayitSayisiAsync(ct);
        if (etiketli < _ayar.MinimumEgitimOrnegi) return false;

        var son = _model.Bilgi?.OrnekSayisi;
        if (son is not null && etiketli - son.Value < _ayar.OtomatikEgitimEtiketEsigi) return false;

        try
        {
            await ModeliEgitAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Otomatik model eğitimi başarısız");
            return false;
        }
    }

    public async Task<ModelEgitimKaydi> ModeliEgitAsync(CancellationToken ct = default)
    {
        ModelEgitimKaydi kayit;
        await _egitimKilidi.WaitAsync(ct);
        try
        {
            await using var db = await _dbf.CreateDbContextAsync(ct);
            var kayitlar = await db.Olumsuzluklar.AsNoTracking()
                .Include(o => o.IsEmirleri)
                .Where(o => o.Oncelik != null && o.OncelikKaynagi != OncelikKaynagi.Yok)
                .ToListAsync(ct);

            if (kayitlar.Count < _ayar.MinimumEgitimOrnegi)
                throw new InvalidOperationException(
                    $"Model eğitimi için en az {_ayar.MinimumEgitimOrnegi} öncelikli kayıt gerekli (şu an {kayitlar.Count}).");

            var ornekler = kayitlar
                .Select(o => new EgitimOrnegi(ModelMetni(o), o.Ekipman, o.Disiplin, o.Oncelik!.Value, o.YzMetni()))
                .ToList();

            var ayarlar = _kurallar.Ayarlar;
            OncelikSeviyesi Hibrit(EgitimOrnegi o, IReadOnlyDictionary<OncelikSeviyesi, double> p) =>
                OncelikHesaplayici.Hesapla(p, KuralMotoru.Degerlendir(o.HamMetin, ayarlar), null, ayarlar).Seviye;

            var bilgi = await Task.Run(() => _model.Egit(ornekler, Hibrit, ct), ct);

            kayit = new ModelEgitimKaydi
            {
                Zaman = bilgi.EgitimZamani,
                OrnekSayisi = bilgi.OrnekSayisi,
                SinifDagilimi = string.Join(", ", bilgi.SinifDagilimi.Select(kv => $"{kv.Key}: {kv.Value}")),
                ModelDogruluk = bilgi.ModelDogruluk,
                ModelBirSeviyeDogruluk = bilgi.ModelBirSeviyeDogruluk,
                HibritDogruluk = bilgi.HibritDogruluk,
                HibritBirSeviyeDogruluk = bilgi.HibritBirSeviyeDogruluk,
            };
            db.ModelEgitimKayitlari.Add(kayit);
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _egitimKilidi.Release();
        }

        await TumunuYenidenHesaplaAsync(ct);
        return kayit;
    }
}

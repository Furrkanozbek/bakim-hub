using System.Text.Json;
using BYTakip.Infrastructure;
using BYTakip.Infrastructure.DisaAktarma;
using BYTakip.Infrastructure.IceAktarma;

namespace BakimHub.Web.Services.ByTakip;

public sealed class FiixSenkronAyari
{
    /// <summary>Otomatik senkron açık mı? (Varsayılan kapalı: önce önizleme + elle içe aktarma ile doğrulanır.)</summary>
    public bool Aktif { get; set; }
    public int AralikDakika { get; set; } = 5;
    /// <summary>Alınacak Fiix bakım tipleri: renk kodu, ad veya id (virgülle). Varsayılan: Düzeltici Bakım (#74BC50).</summary>
    public string BakimTipleri { get; set; } = "74BC50";
    /// <summary>Son başarılı senkronun başladığı an (bir sonraki senkron bu andan sonra değişenleri alır).</summary>
    public DateTime? SonSenkronBaslangici { get; set; }
}

/// <summary>
/// BY Takip'in Outlook + klasör izleyicisinin yerini alır: belirli aralıklarla Fiix'ten değişen iş emirlerini çeker,
/// BY Takip'e içe aktarır ve (BY Takip ayarı açıksa) kesin yeni olumsuzlukları Bakım Takip Excel'ine ekler.
/// </summary>
public sealed class FiixBySenkronServisi(
    FiixBanburyKaynagi kaynak,
    IceAktarmaServisi iceAktarma,
    BakimListesiServisi bakimListesi,
    VeriYollari yollar,
    ILogger<FiixBySenkronServisi> logger) : BackgroundService
{
    private readonly SemaphoreSlim _kilit = new(1, 1);
    private readonly string _ayarDosyasi = Path.Combine(yollar.VeriKlasoru, "fiix-senkron.json");
    private FiixSenkronAyari _ayar = new();

    public FiixSenkronAyari Ayar => _ayar;
    public bool Calisiyor { get; private set; }
    public DateTime? SonCalisma { get; private set; }
    public bool? SonBasarili { get; private set; }
    public string? SonMesaj { get; private set; }
    public event Action? Degisti;

    public async Task AyarlaAsync(bool aktif, int aralikDakika, string bakimTipleri)
    {
        _ayar.Aktif = aktif;
        _ayar.AralikDakika = Math.Clamp(aralikDakika, 2, 120);
        _ayar.BakimTipleri = (bakimTipleri ?? "").Trim();
        await KaydetAsync();
        Degisti?.Invoke();
    }

    /// <summary>Fiix'ten okur ve BY Takip'e gidecekleri gösterir; hiçbir şey yazmaz.</summary>
    public Task<FiixHazirlikSonucu> OnizleAsync(CancellationToken ct = default) => kaynak.HazirlaAsync(null, _ayar.BakimTipleri, ct);

    /// <summary>Senkronu hemen çalıştırır. <paramref name="tam"/> true ise tüm iş emirlerini yeniden tarar.</summary>
    public async Task<IceAktarmaSonucu> SimdiCalistirAsync(bool tam, CancellationToken ct = default)
    {
        await _kilit.WaitAsync(ct);
        Calisiyor = true;
        Degisti?.Invoke();
        var baslangic = DateTime.Now;
        try
        {
            // Saat farkı / gecikmeli kayıtlar için 10 dk geriden başla; tekrar gelenler zaten eşleşir.
            var sonrasi = tam ? null : _ayar.SonSenkronBaslangici?.AddMinutes(-10);
            var hazirlik = await kaynak.HazirlaAsync(sonrasi, _ayar.BakimTipleri, ct);

            IceAktarmaSonucu sonuc;
            if (hazirlik.Rapor.IsEmirleri.Count == 0)
            {
                sonuc = new IceAktarmaSonucu(true, "Fiix API",
                    $"Değişiklik yok ({hazirlik.FiixtenOkunan} iş emri okundu, {hazirlik.GecmisKapaliAtlanan} geçmiş kapalı atlandı).");
            }
            else
            {
                sonuc = await iceAktarma.FiixIceAktarAsync(hazirlik.Rapor, tam ? "Fiix API (tam tarama)" : "Fiix API", ct);
                if (sonuc.Basarili)
                {
                    bakimListesi.OtomatikEklemeIste();
                    await bakimListesi.OtomatikEkleAsync(ct);
                }
            }

            if (hazirlik.Uyarilar.Count > 0)
                sonuc = sonuc with { Ozet = sonuc.Ozet + " · Uyarı: " + string.Join(" ", hazirlik.Uyarilar) };

            if (sonuc.Basarili)
            {
                _ayar.SonSenkronBaslangici = baslangic;
                await KaydetAsync();
            }
            SonBasarili = sonuc.Basarili;
            SonMesaj = sonuc.Basarili ? sonuc.Ozet : $"{sonuc.Ozet}: {sonuc.Hata}";
            return sonuc;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Fiix → BY senkronu başarısız");
            SonBasarili = false;
            SonMesaj = "Senkron başarısız: " + ex.Message;
            return new IceAktarmaSonucu(false, "Fiix API", "Senkron başarısız", ex.Message);
        }
        finally
        {
            SonCalisma = DateTime.Now;
            Calisiyor = false;
            _kilit.Release();
            Degisti?.Invoke();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await YukleAsync();
        try { await Task.Delay(TimeSpan.FromSeconds(15), ct); } catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var vadesi = SonCalisma is null || DateTime.Now - SonCalisma >= TimeSpan.FromMinutes(_ayar.AralikDakika);
                if (_ayar.Aktif && vadesi && !Calisiyor)
                    await SimdiCalistirAsync(tam: _ayar.SonSenkronBaslangici is null, ct);

                // Excel açık olduğu için yazılamamış bekleyen ekleme varsa yeniden dene (BY Takip'in kendi kuralları)
                await bakimListesi.OtomatikEkleAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Fiix → BY senkron döngüsü hatası");
            }

            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task YukleAsync()
    {
        try
        {
            if (File.Exists(_ayarDosyasi))
                _ayar = JsonSerializer.Deserialize<FiixSenkronAyari>(await File.ReadAllTextAsync(_ayarDosyasi)) ?? new();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fiix senkron ayarı okunamadı; varsayılanlar kullanılıyor.");
        }
    }

    private async Task KaydetAsync()
    {
        try
        {
            await File.WriteAllTextAsync(_ayarDosyasi,
                JsonSerializer.Serialize(_ayar, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fiix senkron ayarı kaydedilemedi.");
        }
    }
}

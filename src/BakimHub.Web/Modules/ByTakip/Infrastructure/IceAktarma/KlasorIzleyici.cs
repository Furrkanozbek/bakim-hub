using System.Threading.Channels;
using BYTakip.Infrastructure.DisaAktarma;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BYTakip.Infrastructure.IceAktarma;

/// <summary>
/// İzlenen klasöre (varsayılan: Masaüstü\By veriler) bırakılan OpenWork raporlarını ("Open Work Order Details with Tasks"
/// ve "Banbury Düzeltici Bakım Raporu") otomatik içe aktarır; rapor türü içerikten anlaşılır.
/// Dosya sistemi olaylarını dinler, ayrıca birkaç dakikada bir klasörü tarar. Aynı içerikli dosya (SHA-256) ikinci kez işlenmez.
/// </summary>
public sealed class KlasorIzleyici : BackgroundService
{
    private const string IslenenlerKlasoru = "Islenenler";

    private readonly IceAktarmaServisi _iceAktarma;
    private readonly VeriYollari _yollar;
    private readonly BYTakipAyarlari _ayar;
    private readonly ILogger<KlasorIzleyici> _log;
    private readonly Channel<bool> _tetik = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly SemaphoreSlim _taramaKilidi = new(1, 1);
    private FileSystemWatcher? _izleyici;

    private readonly BakimListesiServisi _bakimListesi;

    public KlasorIzleyici(IceAktarmaServisi iceAktarma, BakimListesiServisi bakimListesi, VeriYollari yollar,
        IOptions<BYTakipAyarlari> ayar, ILogger<KlasorIzleyici> log)
    {
        _iceAktarma = iceAktarma;
        _bakimListesi = bakimListesi;
        _yollar = yollar;
        _ayar = ayar.Value;
        _log = log;
    }

    public string? Klasor => _yollar.IzlenenKlasor;
    public string Desen => _ayar.RaporDosyaDesenleri;

    private IEnumerable<string> Desenler => (_ayar.RaporDosyaDesenleri ?? "*.xls")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public bool Aktif => _ayar.KlasorIzlemeAktif;
    public bool KlasorVar => Klasor is not null && Directory.Exists(Klasor);
    public DateTime? SonTarama { get; private set; }
    public string? SonMesaj { get; private set; }

    /// <summary>Bir içe aktarma tamamlandığında arayüzü yenilemek için.</summary>
    public event Action? Degisti;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Aktif || Klasor is null)
        {
            SonMesaj = "Klasör izleme kapalı.";
            return;
        }

        try { await Task.Delay(TimeSpan.FromSeconds(3), ct); }
        catch (OperationCanceledException) { return; }

        IzleyiciKur();
        var aralik = TimeSpan.FromMinutes(Math.Max(1, _ayar.TaramaAraligiDakika));

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await TaraAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SonMesaj = "Tarama hatası: " + ex.Message;
                _log.LogError(ex, "Klasör tarama hatası");
            }

            // Yeni rapor geldiyse (ya da önceki deneme dosya açık olduğu için yapılamadıysa) Bakım listesine ekle
            try
            {
                if (await _bakimListesi.OtomatikEkleAsync(ct)) Degisti?.Invoke();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Otomatik Bakım listesi ekleme hatası");
            }

            try
            {
                var bekle = Task.Delay(aralik, ct);
                var tetik = _tetik.Reader.WaitToReadAsync(ct).AsTask();
                await Task.WhenAny(bekle, tetik);
                while (_tetik.Reader.TryRead(out _)) { }
                // Dosya kopyalaması bitsin diye kısa bekleme
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void IzleyiciKur()
    {
        if (!KlasorVar)
        {
            SonMesaj = $"İzlenen klasör bulunamadı: {Klasor}";
            _log.LogWarning("İzlenen klasör bulunamadı: {Klasor}", Klasor);
            return;
        }
        try
        {
            _izleyici = new FileSystemWatcher(Klasor!)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _izleyici.Created += (_, _) => _tetik.Writer.TryWrite(true);
            _izleyici.Changed += (_, _) => _tetik.Writer.TryWrite(true);
            _izleyici.Renamed += (_, _) => _tetik.Writer.TryWrite(true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "FileSystemWatcher kurulamadı; yalnızca periyodik tarama yapılacak.");
        }
    }

    /// <summary>Bekleme süresini kısaltıp bir sonraki taramayı hemen başlatır (ör. Outlook'tan yeni rapor alındığında).</summary>
    public void Tetikle() => _tetik.Writer.TryWrite(true);

    /// <summary>Klasörü hemen tarar ve yeni OpenWork raporlarını içe aktarır.</summary>
    public async Task<IReadOnlyList<IceAktarmaSonucu>> TaraAsync(CancellationToken ct = default)
    {
        var sonuclar = new List<IceAktarmaSonucu>();
        if (Klasor is null || !Directory.Exists(Klasor))
        {
            SonMesaj = $"İzlenen klasör bulunamadı: {Klasor}";
            return sonuclar;
        }

        await _taramaKilidi.WaitAsync(ct);
        try
        {
            var secenekler = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 2,
                MatchCasing = MatchCasing.CaseInsensitive,
                IgnoreInaccessible = true,
            };
            var dosyalar = Desenler
                .SelectMany(d => Directory.EnumerateFiles(Klasor, d, secenekler))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(d => !Path.GetFileName(d).StartsWith("~$"))
                .Where(d => !d.Contains(Path.DirectorySeparatorChar + IslenenlerKlasoru + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                .Select(d => new FileInfo(d))
                .OrderBy(f => f.LastWriteTime)
                .ToList();

            foreach (var dosya in dosyalar)
            {
                ct.ThrowIfCancellationRequested();
                var icerik = await OkuAsync(dosya.FullName, ct);
                if (icerik is null) continue;

                var hash = IceAktarmaServisi.Hash(icerik);
                if (await _iceAktarma.DahaOnceIslendiMiAsync(hash, ct)) continue;

                var sonuc = await _iceAktarma.RaporIceAktarAsync(icerik, dosya.Name, ct);
                if (sonuc.Atlandi) continue; // OpenWork raporu değil (ör. Bakım Takip Excel'i); bir daha denenmez
                sonuclar.Add(sonuc);
                if (sonuc.Basarili) _bakimListesi.OtomatikEklemeIste();
                if (sonuc.Basarili && _ayar.IslenenDosyalariTasi) Tasi(dosya);
            }

            SonTarama = DateTime.Now;
            SonMesaj = sonuclar.Count == 0
                ? $"{dosyalar.Count} rapor bulundu, yeni dosya yok."
                : string.Join(" | ", sonuclar.Select(s => $"{s.DosyaAdi}: {(s.Basarili ? s.Ozet : "HATA " + s.Hata)}"));
        }
        finally
        {
            _taramaKilidi.Release();
        }

        if (sonuclar.Count > 0) Degisti?.Invoke();
        return sonuclar;
    }

    /// <summary>Excel dosyayı açık tutuyor olabilir; paylaşımlı okumayı birkaç kez dener.</summary>
    private async Task<byte[]?> OkuAsync(string yol, CancellationToken ct)
    {
        for (var deneme = 0; deneme < 5; deneme++)
        {
            try
            {
                await using var fs = new FileStream(yol, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream();
                await fs.CopyToAsync(ms, ct);
                return ms.ToArray();
            }
            catch (IOException)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (UnauthorizedAccessException ex)
            {
                _log.LogWarning(ex, "Dosya okunamadı: {Yol}", yol);
                return null;
            }
        }
        _log.LogWarning("Dosya kilitli, sonraki taramada denenecek: {Yol}", yol);
        return null;
    }

    private void Tasi(FileInfo dosya)
    {
        try
        {
            var hedefKlasor = Path.Combine(dosya.DirectoryName!, IslenenlerKlasoru);
            Directory.CreateDirectory(hedefKlasor);
            var hedef = Path.Combine(hedefKlasor, $"{DateTime.Now:yyyyMMdd-HHmmss}_{dosya.Name}");
            dosya.MoveTo(hedef);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşlenen dosya taşınamadı: {Dosya}", dosya.FullName);
        }
    }

    public override void Dispose()
    {
        _izleyici?.Dispose();
        base.Dispose();
    }
}

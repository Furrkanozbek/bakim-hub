using System.Runtime.InteropServices;
using BYTakip.Core.Metinler;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BYTakip.Infrastructure.IceAktarma;

/// <summary>
/// Power Automate gerektirmeden günlük raporu doğrudan Outlook'tan alır.
///
/// Birkaç dakikada bir bu bilgisayardaki klasik Outlook masaüstü uygulamasına (COM) bağlanır, Gelen Kutusu'nda
/// (ya da ayarlanan alt klasörde) son günlerde gelen ve konusu "Banbury Düzeltici Bakim Raporu" içeren maillerin
/// .xls/.xlsx eklerini izlenen rapor klasörüne ("Masaüstü\By veriler") kaydeder. Gerisini klasör izleyici yapar:
/// raporu içe aktarır ve kesin yeni olumsuzlukları Bakım listesine ekler. Daha önce işlenmiş ek (SHA-256) tekrar alınmaz.
///
/// Outlook kapalıysa arka planda açılır; maile dokunulmaz (okundu işareti, taşıma, silme yok).
/// Yalnızca konu ve ek adları okunur; Outlook güvenlik uyarısı gerektiren alanlara (gönderen adresi vb.) erişilmez.
/// </summary>
public sealed class OutlookIzleyici : BackgroundService
{
    private const int OlFolderInbox = 6;
    private const int OlMail = 43;
    private const int EnFazlaMail = 500;

    private readonly IceAktarmaServisi _iceAktarma;
    private readonly KlasorIzleyici _klasorIzleyici;
    private readonly VeriYollari _yollar;
    private readonly BYTakipAyarlari _ayar;
    private readonly ILogger<OutlookIzleyici> _log;
    private readonly SemaphoreSlim _kilit = new(1, 1);

    public OutlookIzleyici(IceAktarmaServisi iceAktarma, KlasorIzleyici klasorIzleyici, VeriYollari yollar,
        IOptions<BYTakipAyarlari> ayar, ILogger<OutlookIzleyici> log)
    {
        _iceAktarma = iceAktarma;
        _klasorIzleyici = klasorIzleyici;
        _yollar = yollar;
        _ayar = ayar.Value;
        _log = log;
    }

    public bool Aktif => _ayar.OutlookIzlemeAktif && OperatingSystem.IsWindows();
    public string KonuFiltresi => _ayar.OutlookKonuFiltresi;
    public string KlasorAdi => string.IsNullOrWhiteSpace(_ayar.OutlookKlasoru) ? "Gelen Kutusu" : "Gelen Kutusu\\" + _ayar.OutlookKlasoru;
    public DateTime? SonKontrol { get; private set; }
    public string? SonMesaj { get; private set; }
    public bool SonKontrolBasarili { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Aktif)
        {
            SonMesaj = "Outlook izleme kapalı.";
            return;
        }

        try { await Task.Delay(TimeSpan.FromSeconds(15), ct); }
        catch (OperationCanceledException) { return; }

        var aralik = TimeSpan.FromMinutes(Math.Max(1, _ayar.OutlookTaramaDakika));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await KontrolEtAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // KontrolEtAsync hataları kendisi kaydeder; buraya yalnızca beklenmeyenler düşer
                _log.LogError(ex, "Outlook izleme hatası");
            }

            try { await Task.Delay(aralik, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Outlook'u hemen kontrol eder. Rapor klasörüne yeni kaydedilen ek sayısını döndürür.</summary>
    public async Task<int> KontrolEtAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            SonMesaj = "Outlook izleme yalnızca Windows'ta çalışır.";
            return 0;
        }
        var hedefKlasor = _yollar.IzlenenKlasor;
        if (hedefKlasor is null)
        {
            SonMesaj = "Rapor klasörü (IzlenenKlasor) tanımlı değil.";
            return 0;
        }

        await _kilit.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(hedefKlasor);
            var gecici = Path.Combine(Path.GetTempPath(), "BYTakip-outlook", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(gecici);
            try
            {
                List<OutlookEki> ekler;
                try
                {
                    ekler = await StaIcindeCalistir(() => EkleriAl(gecici), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    SonKontrol = DateTime.Now;
                    SonKontrolBasarili = false;
                    SonMesaj = "Outlook'a bağlanılamadı: " + KisaHata(ex) +
                               " (Klasik Outlook masaüstü uygulaması bu bilgisayarda kurulu ve oturum açık olmalı.)";
                    _log.LogWarning(ex, "Outlook'a bağlanılamadı");
                    return 0;
                }

                var yeni = 0;
                foreach (var ek in ekler)
                {
                    var icerik = await File.ReadAllBytesAsync(ek.GeciciYol, ct);
                    var hedef = Path.Combine(hedefKlasor, ek.DosyaAdi);
                    if (File.Exists(hedef)) continue;
                    if (await _iceAktarma.DahaOnceIslendiMiAsync(IceAktarmaServisi.Hash(icerik), ct)) continue;
                    await File.WriteAllBytesAsync(hedef, icerik, ct);
                    yeni++;
                    _log.LogInformation("Outlook'tan rapor alındı: {Dosya}", ek.DosyaAdi);
                }

                SonKontrol = DateTime.Now;
                SonKontrolBasarili = true;
                SonMesaj = ekler.Count == 0
                    ? $"Son {_ayar.OutlookGeriBakisGun} günde \"{_ayar.OutlookKonuFiltresi}\" konulu ekli mail yok."
                    : yeni == 0
                        ? $"{ekler.Count} rapor eki bulundu, hepsi daha önce işlenmiş."
                        : $"{yeni} yeni rapor alındı ({ekler.Count} ek bulundu); içe aktarılıyor.";

                if (yeni > 0) _klasorIzleyici.Tetikle();
                return yeni;
            }
            finally
            {
                try { Directory.Delete(gecici, recursive: true); } catch { /* geçici klasör */ }
            }
        }
        finally
        {
            _kilit.Release();
        }
    }

    private sealed record OutlookEki(string DosyaAdi, string GeciciYol);

    /// <summary>Outlook nesne modeli (COM) üzerinden eşleşen maillerin rapor eklerini geçici klasöre kaydeder.</summary>
    private List<OutlookEki> EkleriAl(string gecici)
    {
        var sonuc = new List<OutlookEki>();
        var tip = Type.GetTypeFromProgID("Outlook.Application")
                  ?? throw new InvalidOperationException("Klasik Outlook bu bilgisayarda bulunamadı");

        var konu = TurkceMetin.Normallestir(_ayar.OutlookKonuFiltresi);
        var sinir = DateTime.Now.AddDays(-Math.Max(1, _ayar.OutlookGeriBakisGun));
        var serbest = new List<object>();
        // COM nesnelerini sonunda bırakmak için toplar. (dynamic değerler önce object'e çevrilir: yerel işlevler dinamik bağlanamaz)
        object Tut(object nesne) { if (nesne is not null) serbest.Add(nesne); return nesne!; }

        try
        {
            dynamic app = Tut(Activator.CreateInstance(tip)!);
            dynamic ns = Tut((object)app.GetNamespace("MAPI"));
            dynamic klasor = KlasorBul(Tut((object)ns.GetDefaultFolder(OlFolderInbox)), _ayar.OutlookKlasoru, Tut);
            dynamic ogeler = Tut((object)klasor.Items);
            ogeler.Sort("[ReceivedTime]", true); // yeniden eskiye

            int adet = ogeler.Count;
            for (var i = 1; i <= Math.Min(adet, EnFazlaMail); i++)
            {
                dynamic oge = Tut((object)ogeler.Item(i));
                if ((int)oge.Class != OlMail) continue;

                DateTime alinma = oge.ReceivedTime;
                if (alinma < sinir) break;

                string? baslik = oge.Subject;
                if (!TurkceMetin.Normallestir(baslik ?? "").Contains(konu)) continue;

                dynamic ekler = Tut((object)oge.Attachments);
                int ekAdet = ekler.Count;
                for (var j = 1; j <= ekAdet; j++)
                {
                    dynamic ek = Tut((object)ekler.Item(j));
                    string ad = (string?)ek.FileName ?? "";
                    var uzanti = Path.GetExtension(ad).ToLowerInvariant();
                    if (uzanti is not (".xls" or ".xlsx")) continue;

                    var dosyaAdi = $"{alinma:yyyyMMdd-HHmm}_{GuvenliAd(ad)}";
                    var yol = Path.Combine(gecici, dosyaAdi);
                    ek.SaveAsFile(yol);
                    sonuc.Add(new OutlookEki(dosyaAdi, yol));
                }
            }
        }
        finally
        {
            // Outlook'u kapatma (kullanıcı açık tutuyor olabilir); yalnızca COM başvurularını bırak
            if (OperatingSystem.IsWindows())
                for (var k = serbest.Count - 1; k >= 0; k--)
                    try { Marshal.ReleaseComObject(serbest[k]); } catch { /* zaten bırakılmış */ }
        }
        return sonuc;
    }

    /// <summary>"Raporlar" ya da "Raporlar/OpenWork" gibi Gelen Kutusu'nun altındaki klasörü bulur; boşsa Gelen Kutusu.</summary>
    private static object KlasorBul(object gelenKutusu, string? yol, Func<object, object> tut)
    {
        if (string.IsNullOrWhiteSpace(yol)) return gelenKutusu;
        object klasor = gelenKutusu;
        foreach (var parca in yol.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            dynamic k = klasor;
            dynamic altlar = tut((object)k.Folders);
            int adet = altlar.Count;
            object? bulunan = null;
            for (var i = 1; i <= adet; i++)
            {
                dynamic f = tut((object)altlar.Item(i));
                string ad = (string?)f.Name ?? "";
                if (TurkceMetin.Normallestir(ad) == TurkceMetin.Normallestir(parca)) { bulunan = (object)f; break; }
            }
            if (bulunan is null)
                throw new InvalidOperationException($"Outlook klasörü bulunamadı: Gelen Kutusu\\{yol}");
            klasor = bulunan;
        }
        return klasor;
    }

    private static string GuvenliAd(string ad)
    {
        foreach (var ch in Path.GetInvalidFileNameChars()) ad = ad.Replace(ch, '_');
        return ad;
    }

    private static string KisaHata(Exception ex) =>
        ex is COMException com ? $"{com.Message} (0x{com.HResult:X8})" : ex.Message;

    /// <summary>Outlook COM çağrıları tek iş parçacıklı (STA) bir iş parçacığında yapılır.</summary>
    private static Task<T> StaIcindeCalistir<T>(Func<T> is_, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { tcs.SetResult(is_()); }
            catch (Exception ex) { tcs.SetException(ex); }
        })
        {
            IsBackground = true,
            Name = "Outlook izleme",
        };
        if (OperatingSystem.IsWindows()) t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task.WaitAsync(TimeSpan.FromMinutes(3), ct);
    }
}

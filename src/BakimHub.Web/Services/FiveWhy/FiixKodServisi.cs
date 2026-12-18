using System.Text.Json;
using BakimHub.Web.Data;
using BakimHub.Web.Services.Fiix;
using Microsoft.Extensions.Options;

namespace BakimHub.Web.Services.FiveWhy;

/// <summary>Fiix'ten okunan arıza kodu listeleri (diskte önbellek: App_Data/5-why/fiix-kodlari.json).</summary>
public sealed record FiixKodlari(
    DateTime Zaman,
    List<string> Problem,
    List<string> Neden,
    List<string> Aksiyon,
    string Mesaj,
    Dictionary<string, long>? ProblemIdleri = null,
    Dictionary<string, long>? NedenIdleri = null,
    Dictionary<string, long>? AksiyonIdleri = null);

/// <summary>Kod türü (Fiix'e yazarken id aramak için).</summary>
public enum KodTuru { Problem, Neden, Aksiyon }

/// <summary>
/// Fiix'teki arıza kodlarını (problem / neden / aksiyon) API'den okur. Fiix yalnız okunur, hiçbir şey yazılmaz.
/// Fiix sınıfları: RCAProblem / RCACause / RCAAction (strCode + strDescription); farklıysa ayar: FiveWhy:*KoduSiniflari.
/// Listeler günde bir yenilenir (taramayla birlikte) ya da 5 Why Analiz ekranından elle yenilenir.
/// </summary>
public sealed class FiixKodServisi(
    FiixService fiix,
    IWebHostEnvironment env,
    IOptionsMonitor<FiveWhyAyarlari> ayarlar,
    ILogger<FiixKodServisi> logger)
{
    private static readonly string[] AdAlanlari = { "strName", "strCode", "strDescription" };
    private static readonly JsonSerializerOptions DosyaSecenekleri = new() { WriteIndented = true };

    private readonly SemaphoreSlim _kilit = new(1, 1);
    private FiixKodlari? _onbellek;
    private bool _okundu;

    private string Dosya => Path.Combine(env.ContentRootPath, "App_Data", "5-why", "fiix-kodlari.json");

    /// <summary>Son okunan listeler (yoksa null).</summary>
    public FiixKodlari? Onbellek
    {
        get
        {
            if (_okundu) return _onbellek;
            _okundu = true;
            try
            {
                if (File.Exists(Dosya))
                    _onbellek = JsonSerializer.Deserialize<FiixKodlari>(File.ReadAllText(Dosya));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Fiix kod önbelleği okunamadı");
            }
            return _onbellek;
        }
    }

    /// <summary>Liste hiç okunmadıysa ya da eskiyse (eksikse 1, tamsa 24 saat) yeniler; yenilediyse özet döner.</summary>
    public async Task<string?> GerekirseYenileAsync(CancellationToken ct = default)
    {
        var o = Onbellek;
        // Bir liste okunamadıysa (sınıf adı bulunamadı) saatte bir, hepsi okunduysa günde bir yeniden dene
        var eksik = o is null || o.NedenIdleri is not { Count: > 0 } || o.AksiyonIdleri is not { Count: > 0 };
        if (o is not null && DateTime.Now - o.Zaman < TimeSpan.FromHours(eksik ? 1 : 24)) return null;
        return await YenileAsync(ct);
    }

    /// <summary>Üç listeyi Fiix'ten okur ve önbelleğe yazar. Kullanıcıya gösterilecek özet döner.</summary>
    public async Task<string> YenileAsync(CancellationToken ct = default)
    {
        await _kilit.WaitAsync(ct);
        try
        {
            var s = await fiix.GetSettingsAsync();
            if (s is null || string.IsNullOrEmpty(s.ProtectedSecret) || !s.IsEnabled)
                return "Fiix bağlantısı tanımlı değil ya da kapalı; kodlar okunamadı.";

            var ay = ayarlar.CurrentValue;
            var notlar = new List<string>();
            var problem = await ListeOkuAsync(s, "Problem", Siniflar(ay.ProblemKoduSiniflari, "RCAProblem", "Problem"), notlar, ct);
            var neden = await ListeOkuAsync(s, "Neden", Siniflar(ay.NedenKoduSiniflari, "RCACause", "Cause"), notlar, ct);
            var aksiyon = await ListeOkuAsync(s, "Aksiyon", Siniflar(ay.AksiyonKoduSiniflari, "RCAAction", "Action"), notlar, ct);

            var mesaj = "Fiix kodları: " + string.Join(", ", notlar) + ".";
            var eski = Onbellek;
            var yeni = new FiixKodlari(DateTime.Now,
                problem?.Keys.ToList() ?? eski?.Problem ?? new(),
                neden?.Keys.ToList() ?? eski?.Neden ?? new(),
                aksiyon?.Keys.ToList() ?? eski?.Aksiyon ?? new(),
                mesaj,
                problem ?? eski?.ProblemIdleri,
                neden ?? eski?.NedenIdleri,
                aksiyon ?? eski?.AksiyonIdleri);
            _onbellek = yeni;
            _okundu = true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Dosya)!);
                await File.WriteAllTextAsync(Dosya, JsonSerializer.Serialize(yeni, DosyaSecenekleri), ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Fiix kod önbelleği yazılamadı");
            }
            logger.LogInformation("{Mesaj}", mesaj);
            return mesaj;
        }
        finally { _kilit.Release(); }
    }

    /// <summary>Ayarda sınıf adı verildiyse yalnız o denenir; yoksa aday adlar sırayla.</summary>
    private static string[] Siniflar(string[] ayar, params string[] adaylar)
    {
        var verilen = ayar.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToArray();
        return verilen.Length > 0 ? verilen : adaylar;
    }

    /// <summary>Aday sınıfları sırayla dener; bulunamazsa null (önceki liste korunur).</summary>
    /// <summary>
    /// Hub'daki kod metninin ("KOD - Açıklama", yalnız kod ya da yalnız açıklama) Fiix'teki id'si.
    /// Liste hiç okunmadıysa önce Fiix'ten okunur. Bulunamazsa null.
    /// </summary>
    public async Task<long?> IdBulAsync(KodTuru tur, string? kod, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(kod)) return null;
        var o = Onbellek;
        if (Sozluk(o, tur) is not { Count: > 0 })
        {
            await YenileAsync(ct);
            o = Onbellek;
        }
        var sozluk = Sozluk(o, tur);
        if (sozluk is null || sozluk.Count == 0) return null;
        return KodMetni.Bul(kod, sozluk.Keys) is { } anahtar ? sozluk[anahtar] : null;
    }

    private static Dictionary<string, long>? Sozluk(FiixKodlari? o, KodTuru tur) => tur switch
    {
        KodTuru.Problem => o?.ProblemIdleri,
        KodTuru.Neden => o?.NedenIdleri,
        _ => o?.AksiyonIdleri
    };

    private async Task<Dictionary<string, long>?> ListeOkuAsync(FiixConnection s, string tur, string[] siniflar,
        List<string> notlar, CancellationToken ct)
    {
        foreach (var sinif in siniflar)
        {
            try
            {
                var (kayitlar, destek, _) = await fiix.FindAllWithFallbackAsync(s, sinif, new[] { "id" }, AdAlanlari,
                    maxTotal: 5000, ct: ct);
                if (!destek.Contains("strName") && !destek.Contains("strCode") && !destek.Contains("strDescription"))
                    continue; // ad alanı olmayan bir sınıf: işimize yaramaz
                var liste = Gosterim(kayitlar);
                notlar.Add($"{liste.Count} {tur.ToLowerInvariant()} ({sinif})");
                return liste;
            }
            catch (FiixApiException ex)
            {
                logger.LogInformation("Fiix '{Sinif}' sınıfı okunamadı: {Hata}", sinif, ex.Message);
            }
        }
        notlar.Add($"{tur.ToLowerInvariant()} okunamadı ({string.Join(" / ", siniflar)} bulunamadı)");
        return null;
    }

    /// <summary>Kodlar Hub'da "KOD - Açıklama" biçiminde yazılır (Fiix'teki Kod ve Description / Açıklama sütunları); değer: Fiix id.</summary>
    private static Dictionary<string, long> Gosterim(List<JsonElement> kayitlar)
    {
        var sonuc = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in kayitlar)
        {
            if (FiixJson.Long(o, "id") is not long id) continue;
            var kod = Bos(FiixJson.Str(o, "strCode"));
            var ad = Bos(FiixJson.Str(o, "strName")) ?? Bos(FiixJson.Str(o, "strDescription"));
            if (kod is null && ad is null) continue;
            var metin = kod is null || ad is null || string.Equals(kod, ad, StringComparison.OrdinalIgnoreCase)
                ? (kod ?? ad)!
                : $"{kod}{KodMetni.Ayirici}{ad}";
            sonuc.TryAdd(metin, id);
        }
        return sonuc;
    }

    private static string? Bos(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

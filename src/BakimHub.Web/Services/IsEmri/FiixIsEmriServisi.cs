using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using BakimHub.Web.Data;
using BakimHub.Web.Services.Fiix;
using BakimHub.Web.Services.HavaKacak;
using BYTakip.Core.Metinler;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BakimHub.Web.Services.IsEmri;

/// <summary>Fiix kaydı: ekranda Türkçe adı (<see cref="Ad"/>), Fiix'teki adı (<see cref="Orijinal"/>). Fiix'e yalnızca id gider.</summary>
public sealed record FiixDeger(long Id, string Ad, string Orijinal)
{
    public bool Cevrildi => !string.Equals(Ad, Orijinal, StringComparison.Ordinal);
}

/// <summary>Formda / Excel'de seçilebilecek Fiix listeleri (Fiix'ten 30 dk önbellek; Türkçe adlar her çağrıda uygulanır).</summary>
public sealed record IsEmriListeleri(
    List<FiixDeger> BakimTipleri,
    List<FiixDeger> Oncelikler,
    List<FiixDeger> Durumlar,
    List<FiixUser> Kullanicilar,
    FiixDeger? VarsayilanDurum,
    IReadOnlyList<GorevTuru> GorevTurleri,
    DateTime Zaman);

/// <summary>Bir labor task (iş tanımı).</summary>
public sealed class GorevGirdisi
{
    public string? Aciklama { get; set; }

    /// <summary>Tahmini süre, dakika. Fiix'e saat (ondalık) olarak yazılır: 15 dk → 0,25.</summary>
    public int? SureDk { get; set; }

    /// <summary>Fiix intTaskType değeri.</summary>
    public int? Tur { get; set; }

    /// <summary>Boşsa iş emrinin atanan kullanıcısı.</summary>
    public long? AtananId { get; set; }

    public bool Bos => string.IsNullOrWhiteSpace(Aciklama) && (SureDk ?? 0) == 0;
}

/// <summary>Açılacak iş emri (form ya da Excel satır grubu).</summary>
public sealed class IsEmriGirdisi
{
    public long? MakineId { get; set; }
    public long? AltEkipmanId { get; set; }
    public long? BakimTipiId { get; set; }
    public long? OncelikId { get; set; }

    /// <summary>Boşsa varsayılan başlangıç durumu ("Open/Açık", yoksa "Requested/Talep").</summary>
    public long? DurumId { get; set; }

    public string? Aciklama { get; set; }
    public long? AtananId { get; set; }
    public List<GorevGirdisi> Gorevler { get; set; } = new();

    public int ToplamDakika => Gorevler.Where(g => !string.IsNullOrWhiteSpace(g.Aciklama)).Sum(g => Math.Max(0, g.SureDk ?? 0));
}

public sealed record IsEmriSonucu(bool Basarili, long? Id, string? Kod, IReadOnlyList<string> Uyarilar, string? Hata);

/// <summary>Bu Fiix kiracısında bulunan tahmini süre alanları (ilk kullanımda denenerek bulunur).</summary>
public sealed record FiixIsEmriAlanlari(string? IsEmriSure, string? GorevSure, IReadOnlyList<string> Notlar, DateTime Zaman);

/// <summary>Fiix'teki mevcut görevlerde kullanılan intTaskType değerleri (tür eşlemesini doğrulamak için).</summary>
public sealed record GorevTuruOrnegi(int Deger, int Adet, string? OrnekAciklama, string? AyardakiAd);

public sealed record AltEkipman(VarlikDugumu Dugum, string Yol);

/// <summary>
/// Fiix'te iş emri açar:
///   1) WorkOrder (AddRequest: açıklama, tesis, durum, bakım tipi, öncelik, talep eden, toplam tahmini saat)
///   2) WorkOrderAsset (makine ya da alt ekipman) + WorkOrderTask'lar (labor task: açıklama, tür, atanan, tahmini saat)
///      → mümkünse tek BatchRequest ile, olmazsa tek tek
///   3) İş emri geri okunur: kod ve toplam tahmini saat doğrulanır.
/// Fiix'te "Estimated Labor Hours" SAAT cinsindendir (0,15 = 9 dk); dakikalar /60 ile çevrilip 2 haneye yuvarlanır.
/// Fiix'te iş emri ataması görevler üzerinden yapılır: atanan kullanıcı her göreve yazılır.
/// </summary>
public sealed class FiixIsEmriServisi(
    IDbContextFactory<HubDbContext> dbFactory,
    FiixService fiix,
    FiixWorkOrderService fiixIsEmirleri,
    HavaKacakServisi hk,
    HavaKacakVarlikServisi varliklar,
    FiixCeviriServisi ceviri,
    AuditService audit,
    IOptionsMonitor<FiixIsEmriAyarlari> ayarlar,
    ILogger<FiixIsEmriServisi> logger)
{
    /// <summary>Hub'daki uygulama adresi (Applications.Url); yetki bu kayda göre verilir.</summary>
    public const string ModulAdresi = "/is-emri";

    private static readonly object ClientVersion = new { major = 2, minor = 8, patch = 1 };
    private static readonly CultureInfo Tr = new("tr-TR");

    private static readonly string[] IsEmriSureAdaylari = { "dblTimeEstimatedHours", "dblEstimatedHours", "dblEstimatedLaborHours", "dblTimeEstimated" };
    private static readonly string[] GorevSureAdaylari = { "dblTimeEstimatedHours", "dblEstimatedHours", "dblTimeEstimated" };

    private readonly SemaphoreSlim _listeKilidi = new(1, 1);
    private readonly SemaphoreSlim _alanKilidi = new(1, 1);
    private HamListeler? _ham;

    private sealed record HamListeler(List<FiixSecenek> Tipler, List<FiixSecenek> Oncelikler, List<FiixSecenek> Durumlar,
        List<FiixUser> Kullanicilar, DateTime Zaman);
    private FiixIsEmriAlanlari? _alanlar;

    public FiixIsEmriAyarlari Ayar => ayarlar.CurrentValue;

    /// <summary>Dakika → Fiix saati (2 hane): 15 → 0,25 · 10 → 0,17 · 90 → 1,5.</summary>
    public static double DakikadanSaate(int dakika) => Math.Round(dakika / 60.0, 2, MidpointRounding.AwayFromZero);

    // =====================================================================
    // Yetki
    // =====================================================================

    /// <summary>Yönetici ya da "Fiix İş Emri" modülü açık kullanıcı (tipinden ya da ek yetkiyle).</summary>
    public async Task<bool> YetkiliMiAsync(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return false;
        if (user.IsInRole(Roles.Admin)) return true;
        var id = user.GetUserId();
        if (id is null) return false;
        await using var db = await dbFactory.CreateDbContextAsync();
        var idler = (await KullaniciTipiServisi.ErisimliUygulamaIdleriAsync(db, id)).ToList(); // tipten gelen + ek yetkiler
        return await db.Applications.AsNoTracking().AnyAsync(a =>
            idler.Contains(a.Id) && a.IsActive && a.Url == ModulAdresi);
    }

    // =====================================================================
    // Listeler ve varlık ağacı
    // =====================================================================

    public async Task<IsEmriListeleri> ListelerAsync(bool yenile = false, CancellationToken ct = default)
    {
        var ham = _ham;
        if (yenile || ham is null || DateTime.UtcNow - ham.Zaman > TimeSpan.FromMinutes(30))
        {
            await _listeKilidi.WaitAsync(ct);
            try
            {
                ham = _ham;
                if (yenile || ham is null || DateTime.UtcNow - ham.Zaman > TimeSpan.FromMinutes(30))
                {
                    ham = new HamListeler(
                        await hk.BakimTipleriAsync(ct),                // Fiix MaintenanceType
                        await hk.OnceliklerAsync(ct),                  // Fiix Priority (intOrder sırasıyla)
                        await hk.DurumlarAsync(ct),                    // Fiix WorkOrderStatus
                        await fiixIsEmirleri.GetUsersAsync(ct),
                        DateTime.UtcNow);
                    _ham = ham;
                }
            }
            finally { _listeKilidi.Release(); }
        }

        // Türkçe adlar her çağrıda uygulanır: ayar ekranındaki değişiklik hemen görünür
        var trSira = StringComparer.Create(Tr, true);
        List<FiixDeger> Cevir(IEnumerable<FiixSecenek> l) => l.Select(x => new FiixDeger(x.Id, ceviri.Turkce(x.Ad), x.Ad)).ToList();
        var tipler = Cevir(ham.Tipler).OrderBy(x => x.Ad, trSira).ToList();
        var oncelikler = Cevir(ham.Oncelikler);
        var durumlar = Cevir(ham.Durumlar).OrderBy(x => x.Ad, trSira).ToList();
        var varsayilan = IlkEslesen(durumlar, "open", "acik") ?? IlkEslesen(durumlar, "request", "talep", "istek");

        return new IsEmriListeleri(tipler, oncelikler, durumlar, ham.Kullanicilar, varsayilan, Ayar.EtkinGorevTurleri, ham.Zaman);
    }

    /// <summary>Hava Kaçak modülüyle ortak Fiix varlık ağacı (12 saatte bir yenilenir; kategoriler Hava kaçak → Ayarlar'dan).</summary>
    public Task<HavaKacakVarlikServisi.Agac> AgacAsync(CancellationToken ct = default) => varliklar.AgacAsync(ct);

    public VarlikAgaciDurumu AgacDurumu => varliklar.Durum;

    /// <summary>Makinenin altındaki tüm alt ekipmanlar, makineden itibaren yollarıyla.</summary>
    public static List<AltEkipman> AltEkipmanlar(HavaKacakVarlikServisi.Agac agac, long makineId)
        => agac.AltEkipmanlar(makineId).Select(x => new AltEkipman(x.Dugum, x.Yol)).ToList();

    /// <summary>Kısmı Hub adıyla (Banbury, Pişirme …), Fiix adıyla (Mixing, Curing …) ya da Fiix koduyla bulur (Excel için).</summary>
    public static (VarlikKisim? Kisim, string? Hata) KisimBul(HavaKacakVarlikServisi.Agac agac, string? metin)
    {
        var n = TurkceMetin.Normallestir(metin);
        if (n.Length == 0) return (null, null);
        var bulunan = agac.Kisimlar.Where(k =>
            TurkceMetin.Normallestir(k.Ad) == n ||
            k.Dugumler.Any(d => TurkceMetin.Normallestir(d.Ad) == n || TurkceMetin.Normallestir(d.Kod) == n)).ToList();
        return bulunan.Count switch
        {
            1 => (bulunan[0], null),
            0 => (null, $"\"{metin}\" adında kısım yok ({string.Join(", ", agac.Kisimlar.Select(k => k.Ad))})"),
            _ => (null, $"\"{metin}\" birden fazla kısımla eşleşti; listedeki adı yazın")
        };
    }

    // =====================================================================
    // Fiix alan keşfi (tahmini süre alanları, görev türleri)
    // =====================================================================

    public async Task<FiixIsEmriAlanlari> AlanlarAsync(bool yenile = false, CancellationToken ct = default)
    {
        if (!yenile && _alanlar is { } a) return a;
        await _alanKilidi.WaitAsync(ct);
        try
        {
            if (!yenile && _alanlar is { } a2) return a2;
            var s = await FiixAyariAsync();
            var notlar = new List<string>();
            var wo = await AlanBulAsync(s, "WorkOrder", Ayar.IsEmriTahminiSureAlani, IsEmriSureAdaylari, notlar, ct);
            var gorev = await AlanBulAsync(s, "WorkOrderTask", Ayar.GorevTahminiSureAlani, GorevSureAdaylari, notlar, ct);
            _alanlar = new FiixIsEmriAlanlari(wo, gorev, notlar, DateTime.UtcNow);
            logger.LogInformation("Fiix iş emri: tahmini süre alanları iş emri={Wo}, görev={Gorev}", wo ?? "-", gorev ?? "-");
            return _alanlar;
        }
        finally { _alanKilidi.Release(); }
    }

    private async Task<string?> AlanBulAsync(FiixConnection s, string sinif, string? ayardaki, string[] adaylar,
        List<string> notlar, CancellationToken ct)
    {
        var liste = string.IsNullOrWhiteSpace(ayardaki) ? adaylar : new[] { ayardaki.Trim() };
        foreach (var alan in liste)
        {
            try
            {
                using var _ = await fiix.SendAsync(s, FiixService.Find(sinif, $"id, {alan}", 1), ct);
                notlar.Add($"bulundu: {sinif}.{alan}");
                return alan;
            }
            catch (FiixApiException ex)
            {
                notlar.Add($"yok: {sinif}.{alan} ({ex.Message})");
            }
        }
        return null;
    }

    /// <summary>Son görevlerdeki intTaskType değerleri: ayardaki tür adlarının doğru sayıya karşılık geldiğini görmek için.</summary>
    public async Task<List<GorevTuruOrnegi>> GorevTuruOrnekleriAsync(CancellationToken ct = default)
    {
        var s = await FiixAyariAsync();
        const string alanlar = "id, intTaskType, strDescription";
        JsonDocument d;
        try { d = await fiix.SendAsync(s, FiixService.Find("WorkOrderTask", alanlar, 500, null, "id DESC"), ct); }
        catch (FiixApiException) { d = await fiix.SendAsync(s, FiixService.Find("WorkOrderTask", alanlar, 500), ct); }

        using (d)
        {
            if (!d.RootElement.TryGetProperty("objects", out var objs) || objs.ValueKind != JsonValueKind.Array) return new();
            return objs.EnumerateArray()
                .Select(o => (Tur: (int)(FiixJson.Long(o, "intTaskType") ?? -1), Aciklama: FiixJson.Str(o, "strDescription")))
                .GroupBy(x => x.Tur)
                .Select(g => new GorevTuruOrnegi(g.Key, g.Count(),
                    g.Select(x => x.Aciklama).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)),
                    Ayar.EtkinGorevTurleri.FirstOrDefault(t => t.Deger == g.Key)?.Ad))
                .OrderBy(x => x.Deger)
                .ToList();
        }
    }

    // =====================================================================
    // Doğrulama
    // =====================================================================

    public static List<string> Dogrula(IsEmriGirdisi g)
    {
        var h = new List<string>();
        if (g.MakineId is null) h.Add("Makine seçilmedi.");
        if (g.BakimTipiId is null) h.Add("Bakım tipi seçilmedi.");
        if (string.IsNullOrWhiteSpace(g.Aciklama)) h.Add("Sorun açıklaması boş.");
        else if (g.Aciklama.Length > 4000) h.Add("Sorun açıklaması 4000 karakteri geçemez.");
        for (var i = 0; i < g.Gorevler.Count; i++)
        {
            var t = g.Gorevler[i];
            if (t.Bos) continue;
            if (string.IsNullOrWhiteSpace(t.Aciklama)) h.Add($"{i + 1}. iş tanımının açıklaması boş.");
            if (t.SureDk is < 0 or > 100_000) h.Add($"{i + 1}. iş tanımının süresi geçersiz (0 – 100.000 dk).");
        }
        return h;
    }

    // =====================================================================
    // İş emri aç
    // =====================================================================

    /// <param name="gorunenAd">Hub kullanıcısının adı soyadı: aynı adlı Fiix kullanıcısı "talep eden" olur.</param>
    /// <param name="kaynak">Denetim kaydı için: "form" ya da "Excel".</param>
    public async Task<IsEmriSonucu> AcAsync(IsEmriGirdisi g, string? hubKullaniciId, string? hubKullaniciAdi, string? gorunenAd,
        string kaynak, CancellationToken ct = default)
    {
        var hatalar = Dogrula(g);
        if (hatalar.Count > 0) return new(false, null, null, Array.Empty<string>(), string.Join(" ", hatalar));

        var uyarilar = new List<string>();
        long? woId = null;
        string? woKod = null;
        try
        {
            var s = await FiixAyariAsync();
            var listeler = await ListelerAsync(ct: ct);
            var alanlar = await AlanlarAsync(ct: ct);
            var agac = await varliklar.AgacAsync(ct);

            var varlikId = g.AltEkipmanId ?? g.MakineId!.Value;
            var varlik = agac.Bul(varlikId);
            var siteId = varlik?.SiteId
                         ?? agac.Yol(varlikId).LastOrDefault(d => d.Tur == VarlikTuru.Tesis)?.Id
                         ?? await VarlikSitesiAsync(s, varlikId, ct)
                         ?? throw new FiixApiException("Seçilen ekipmanın Fiix'te tesis (site) bilgisi yok; iş emri açılamaz.");
            var durumId = g.DurumId ?? listeler.VarsayilanDurum?.Id
                          ?? throw new FiixApiException("Yeni iş emri için Fiix durumu bulunamadı; durumu elle seçin.");

            // ---- görevler ----
            var varsayilanTur = Ayar.EtkinGorevTurleri.Count > 0 ? Ayar.EtkinGorevTurleri[0].Deger : 0;
            var gorevler = g.Gorevler.Where(t => !string.IsNullOrWhiteSpace(t.Aciklama)).ToList();
            if (gorevler.Count == 0 && g.AtananId is not null && Ayar.GorevsizAtamadaTekGorevAc)
                gorevler.Add(new GorevGirdisi { Aciklama = Kisalt(g.Aciklama!.Trim(), 500), Tur = varsayilanTur, AtananId = g.AtananId });

            var toplamDk = gorevler.Sum(t => Math.Max(0, t.SureDk ?? 0));
            var toplamSaat = DakikadanSaate(toplamDk);

            // ---- 1) iş emri ----
            var talepEden = string.IsNullOrWhiteSpace(gorunenAd) ? null : KullaniciBul(listeler.Kullanicilar, gorunenAd)?.Id;
            var aciklama = g.Aciklama!.Trim();
            if (talepEden is null && !string.IsNullOrWhiteSpace(gorunenAd))
                aciklama += $"\n— Bakım Hub ile açan: {gorunenAd}";

            var temel = new Dictionary<string, object?>
            {
                ["className"] = "WorkOrder",
                ["strDescription"] = aciklama,
                ["intSiteID"] = siteId,
                ["intWorkOrderStatusID"] = durumId,
                ["intMaintenanceTypeID"] = g.BakimTipiId
            };
            var ek = new Dictionary<string, object?>();
            if (g.OncelikId is long p) ek["intPriorityID"] = p;
            if (talepEden is long te) ek["intRequestedByUserID"] = te;
            if (toplamDk > 0 && alanlar.IsEmriSure is string sureAlani) ek[sureAlani] = toplamSaat;

            JsonDocument yanit;
            try
            {
                yanit = await fiix.SendAsync(s, FiixService.Add("WorkOrder", Birlestir(temel, ek), "id, strCode"), ct);
                ek.Clear();
            }
            catch (FiixApiException ex) when (ek.Count > 0)
            {
                // Bazı alanlar API kullanıcısına kapalı olabilir: zorunlu alanlarla aç, kalanları tek tek güncellemeyi dene
                logger.LogWarning(ex, "Fiix iş emri tüm alanlarla açılamadı, zorunlu alanlarla deneniyor");
                yanit = await fiix.SendAsync(s, FiixService.Add("WorkOrder", temel, "id, strCode"), ct);
            }

            using (yanit)
            {
                var nesne = yanit.RootElement.TryGetProperty("object", out var o) ? o : default;
                woId = nesne.ValueKind == JsonValueKind.Object ? FiixJson.Long(nesne, "id") : null;
                woKod = nesne.ValueKind == JsonValueKind.Object ? FiixJson.Str(nesne, "strCode") : null;
            }
            if (woId is null) throw new FiixApiException("Fiix iş emrini kaydetti ancak id döndürmedi.");

            foreach (var (alan, deger) in ek)
            {
                try
                {
                    var obj = new Dictionary<string, object?> { ["id"] = woId, ["className"] = "WorkOrder", [alan] = deger };
                    using var _ = await fiix.SendAsync(s, FiixService.Change("WorkOrder", alan, obj), ct);
                }
                catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
                {
                    uyarilar.Add($"{AlanAdi(alan)} yazılamadı: {Aciklama(ex)}");
                }
            }

            // ---- 2) ekipman + görevler ----
            var kayitlar = new List<EkKaydi>
            {
                new("Ekipman bağlantısı", "WorkOrderAsset", new Dictionary<string, object?>
                {
                    ["className"] = "WorkOrderAsset",
                    ["intWorkOrderID"] = woId,
                    ["intAssetID"] = varlikId
                }, null, null)
            };
            for (var i = 0; i < gorevler.Count; i++)
            {
                var t = gorevler[i];
                var obj = new Dictionary<string, object?>
                {
                    ["className"] = "WorkOrderTask",
                    ["intWorkOrderID"] = woId,
                    ["intAssetID"] = varlikId,
                    ["strDescription"] = Kisalt(t.Aciklama!.Trim(), 1000),
                    ["intTaskType"] = t.Tur ?? varsayilanTur,
                    ["intOrder"] = i
                };
                if ((t.AtananId ?? g.AtananId) is long atanan) obj["intAssignedToUserID"] = atanan;
                string? gorevSure = null;
                if (t.SureDk is > 0 && alanlar.GorevSure is string gs)
                {
                    obj[gs] = DakikadanSaate(t.SureDk.Value);
                    gorevSure = gs;
                }
                kayitlar.Add(new EkKaydi($"{i + 1}. iş tanımı", "WorkOrderTask", obj, gorevSure, Kisalt(t.Aciklama.Trim(), 1000)));
            }
            await KayitlariEkleAsync(s, woId.Value, varlikId, kayitlar, uyarilar, ct);

            // Muayene görevleri: sonuç adlarını Pass/Fail yerine Sağlam/Arızalı yap (yalnızca bu iş emrinin yeni görevleri)
            var muayeneler = kayitlar.Where(k => k.Muayene(Ayar.MuayeneTurDegeri)).ToList();
            if (muayeneler.Count > 0)
            {
                var idler = muayeneler.Where(k => k.OlusanId is not null).Select(k => k.OlusanId!.Value).ToList();
                if (idler.Count < muayeneler.Count)
                    uyarilar.Add("Bazı muayene görevlerinin Fiix id'si alınamadı; sonuç adları Fiix'te Pass/Fail kalabilir.");
                if (idler.Count > 0) await MuayeneEtiketleriAsync(s, idler, uyarilar, ct);
            }

            if (gorevler.Count > 0 && alanlar.GorevSure is null && gorevler.Any(t => t.SureDk is > 0))
                uyarilar.Add("Fiix'te görev tahmini süre alanı bulunamadı; görev süreleri yazılmadı (Fiix İş Emri → Ayarlar).");

            // ---- 3) geri oku: kod ve toplam tahmini saat ----
            woKod = await DogrulaVeTamamlaAsync(s, woId.Value, woKod, toplamDk, toplamSaat, alanlar.IsEmriSure, uyarilar, ct);
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Fiix iş emri açılamadı (iş emri id: {Id})", woId);
            if (woId is null)
            {
                await audit.LogAsync(AuditAction.FiixIsEmriAcildi, hubKullaniciId, hubKullaniciAdi, success: false,
                    details: $"Fiix iş emri açılamadı ({kaynak}): {Aciklama(ex)}");
                return new(false, null, null, uyarilar, Aciklama(ex));
            }
            uyarilar.Add($"İş emri açıldı ancak tamamlanamadı: {Aciklama(ex)}");
        }

        var kod = woKod ?? $"#{woId}";
        await audit.LogAsync(AuditAction.FiixIsEmriAcildi, hubKullaniciId, hubKullaniciAdi,
            details: $"Fiix iş emri {kod} açıldı ({kaynak}) · {Kisalt(g.Aciklama?.Trim(), 200)}"
                     + (uyarilar.Count > 0 ? $" · uyarı: {string.Join(" | ", uyarilar)}" : ""));
        return new(true, woId, woKod, uyarilar, null);
    }

    private sealed class EkKaydi(string ad, string sinif, Dictionary<string, object?> nesne, string? sureAlani, string? aciklama)
    {
        public string Ad { get; } = ad;
        public string Sinif { get; } = sinif;
        public Dictionary<string, object?> Nesne { get; } = nesne;
        public string? SureAlani { get; } = sureAlani;
        public string? Aciklama { get; } = aciklama;

        /// <summary>Fiix'te oluşan kaydın id'si (muayene sonuç adları için gerekir).</summary>
        public long? OlusanId { get; set; }

        public bool Muayene(int muayeneTuru)
            => Sinif == "WorkOrderTask" && Nesne.TryGetValue("intTaskType", out var t) && t is int i && i == muayeneTuru;
    }

    /// <summary>Ekipman bağlantısı ve görevler: önce tek BatchRequest, olmazsa (ya da başarısız olanlar) tek tek.</summary>
    private async Task KayitlariEkleAsync(FiixConnection s, long woId, long varlikId, List<EkKaydi> kayitlar,
        List<string> uyarilar, CancellationToken ct)
    {
        var kalan = kayitlar;
        if (Ayar.TopluIstekKullan && kayitlar.Count > 1)
        {
            try
            {
                var istek = new
                {
                    _maCn = "BatchRequest",
                    clientVersion = ClientVersion,
                    requests = kayitlar.Select(k => FiixService.Add(k.Sinif, k.Nesne)).ToArray()
                };
                using var d = await fiix.SendAsync(s, istek, ct);
                if (d.RootElement.TryGetProperty("responses", out var yanitlar) && yanitlar.ValueKind == JsonValueKind.Array
                    && yanitlar.GetArrayLength() == kayitlar.Count)
                {
                    kalan = new List<EkKaydi>();
                    for (var i = 0; i < kayitlar.Count; i++)
                    {
                        if (yanitlar[i].TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
                            kalan.Add(kayitlar[i]);
                        else
                            kayitlar[i].OlusanId = NesneId(yanitlar[i]);
                    }
                }
                else
                {
                    kalan = await EksikleriBulAsync(s, woId, varlikId, kayitlar, ct);
                }
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
            {
                // Fiix toplu isteği desteklemiyor ya da yanıt alınamadı: oluşmuş olanları tekrar ekleme
                logger.LogInformation(ex, "Fiix BatchRequest kullanılamadı; kayıtlar tek tek gönderilecek");
                kalan = await EksikleriBulAsync(s, woId, varlikId, kayitlar, ct);
            }
        }

        foreach (var k in kalan)
            await TekEkleAsync(s, k, uyarilar, ct);
    }

    private async Task TekEkleAsync(FiixConnection s, EkKaydi k, List<string> uyarilar, CancellationToken ct)
    {
        try
        {
            using var d = await fiix.SendAsync(s, FiixService.Add(k.Sinif, k.Nesne), ct);
            k.OlusanId = NesneId(d.RootElement);
        }
        catch (FiixApiException ex) when (k.SureAlani is not null && k.Nesne.ContainsKey(k.SureAlani))
        {
            // Süre alanı yazılamıyorsa görevi süresiz ekle
            k.Nesne.Remove(k.SureAlani);
            try
            {
                using var d = await fiix.SendAsync(s, FiixService.Add(k.Sinif, k.Nesne), ct);
                k.OlusanId = NesneId(d.RootElement);
                uyarilar.Add($"{k.Ad}: tahmini süre yazılamadı ({ex.Message}); süresiz eklendi.");
            }
            catch (Exception ex2) when (ex2 is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
            {
                uyarilar.Add($"{k.Ad} eklenemedi: {Aciklama(ex2)}");
            }
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            uyarilar.Add($"{k.Ad} eklenemedi: {Aciklama(ex)}");
        }
    }

    /// <summary>Toplu istek yarım kaldıysa Fiix'te zaten oluşmuş kayıtları ayıklar (iki kez eklenmesin).</summary>
    private async Task<List<EkKaydi>> EksikleriBulAsync(FiixConnection s, long woId, long varlikId, List<EkKaydi> kayitlar, CancellationToken ct)
    {
        try
        {
            var f = new object[] { new { ql = "intWorkOrderID = ?", parameters = new object[] { woId } } };
            var gorevler = await fiix.FindAllAsync(s, "WorkOrderTask", "id, strDescription", f, ct: ct);
            var varlikVar = (await fiix.FindAllAsync(s, "WorkOrderAsset", "id, intAssetID", f, ct: ct))
                .Any(a => FiixJson.Long(a, "intAssetID") == varlikId);
            var mevcut = gorevler.Select(x => TurkceMetin.Normallestir(FiixJson.Str(x, "strDescription"))).ToList();
            var mevcutId = gorevler.Select(x => FiixJson.Long(x, "id")).ToList();

            var sonuc = new List<EkKaydi>();
            foreach (var k in kayitlar)
            {
                if (k.Sinif == "WorkOrderAsset") { if (!varlikVar) sonuc.Add(k); continue; }
                var n = TurkceMetin.Normallestir(k.Aciklama);
                var i = mevcut.IndexOf(n);
                if (i >= 0)
                {
                    k.OlusanId = mevcutId[i];
                    mevcut.RemoveAt(i); // aynı açıklamalı iki görev olabilir: birini düş
                    mevcutId.RemoveAt(i);
                }
                else sonuc.Add(k);
            }
            return sonuc;
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Fiix iş emri {Id}: mevcut görevler okunamadı", woId);
            return kayitlar;
        }
    }

    private async Task<string?> DogrulaVeTamamlaAsync(FiixConnection s, long woId, string? woKod, int toplamDk, double toplamSaat,
        string? sureAlani, List<string> uyarilar, CancellationToken ct)
    {
        // İş emri düzeyinde alan yoksa Fiix tahmini işçilik süresini görevlerden toplar; uyarı gerekmez.
        var okunacak = sureAlani is not null && toplamDk > 0;
        if (woKod is not null && !okunacak) return woKod;

        double? okunan = null;
        try
        {
            var f = new object[] { new { ql = "id = ?", parameters = new object[] { woId } } };
            var alanlar = "id, strCode" + (okunacak ? ", " + sureAlani : "");
            using var d = await fiix.SendAsync(s, FiixService.Find("WorkOrder", alanlar, 1, f), ct);
            if (d.RootElement.TryGetProperty("objects", out var objs) && objs.ValueKind == JsonValueKind.Array && objs.GetArrayLength() > 0)
            {
                woKod ??= FiixJson.Str(objs[0], "strCode");
                if (okunacak) okunan = Sayi(objs[0], sureAlani!);
            }
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogInformation(ex, "Fiix iş emri {Id} geri okunamadı", woId);
            return woKod;
        }

        if (okunacak && (okunan is null || Math.Abs(okunan.Value - toplamSaat) > 0.005))
        {
            // Fiix görevlerden yeniden hesaplamış ya da alanı yok saymış olabilir: toplamı açıkça yaz
            try
            {
                var obj = new Dictionary<string, object?> { ["id"] = woId, ["className"] = "WorkOrder", [sureAlani!] = toplamSaat };
                using var _ = await fiix.SendAsync(s, FiixService.Change("WorkOrder", sureAlani!, obj), ct);
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
            {
                uyarilar.Add($"Toplam tahmini süre ({toplamSaat.ToString("0.##", Tr)} saat) iş emrine yazılamadı; Fiix'te {okunan?.ToString("0.##", Tr) ?? "boş"} görünüyor: {Aciklama(ex)}");
            }
        }
        return woKod;
    }

    /// <summary>
    /// Muayene görevlerinin sonuç adlarını yazar. Fiix'te her muayene görevinin sonuçları ayrı <c>TaskResultValue</c>
    /// kayıtlarıdır (strTaskResult = PASS / FAIL / NA, strLabel = ekranda görünen ad). Varsa ad değiştirilir, yoksa eklenir.
    /// Yalnızca Hub'ın az önce açtığı görevlere dokunulur.
    /// </summary>
    private async Task MuayeneEtiketleriAsync(FiixConnection s, List<long> gorevIdleri, List<string> uyarilar, CancellationToken ct)
    {
        var y = ceviri.Ayar;
        var etiket = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PASS"] = y.MuayeneGecti,
            ["FAIL"] = y.MuayeneKaldi,
            ["NA"] = y.MuayeneUygulanamaz
        };

        async Task<List<(string Ad, object Istek)>> HesaplaAsync()
        {
            var f = new object[]
            {
                new { ql = $"intWorkOrderTaskID IN ({string.Join(",", gorevIdleri.Select(_ => "?"))})", parameters = gorevIdleri.Cast<object>().ToArray() }
            };
            var mevcut = await fiix.FindAllAsync(s, "TaskResultValue", "id, intWorkOrderTaskID, strLabel, strTaskResult", f, ct: ct);
            var liste = new List<(string, object)>();
            foreach (var gorevId in gorevIdleri)
            {
                var bu = mevcut.Where(v => FiixJson.Long(v, "intWorkOrderTaskID") == gorevId).ToList();
                foreach (var v in bu)
                {
                    var tur = FiixJson.Str(v, "strTaskResult");
                    if (tur is null || !etiket.TryGetValue(tur, out var ad) || FiixJson.Str(v, "strLabel") == ad || FiixJson.Long(v, "id") is not long vid) continue;
                    liste.Add(($"{ad} etiketi", FiixService.Change("TaskResultValue", "strLabel",
                        new Dictionary<string, object?> { ["id"] = vid, ["className"] = "TaskResultValue", ["strLabel"] = ad })));
                }
                foreach (var tur in new[] { "PASS", "FAIL" })
                {
                    if (bu.Any(v => string.Equals(FiixJson.Str(v, "strTaskResult"), tur, StringComparison.OrdinalIgnoreCase))) continue;
                    liste.Add(($"{etiket[tur]} sonucu", FiixService.Add("TaskResultValue", new Dictionary<string, object?>
                    {
                        ["className"] = "TaskResultValue",
                        ["intWorkOrderTaskID"] = gorevId,
                        ["strTaskResult"] = tur,
                        ["strLabel"] = etiket[tur]
                    })));
                }
            }
            return liste;
        }

        List<(string Ad, object Istek)> istekler;
        try { istekler = await HesaplaAsync(); }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            uyarilar.Add($"Muayene sonuç adları okunamadı; Fiix'te Pass/Fail görünebilir ({Aciklama(ex)}).");
            return;
        }
        if (istekler.Count == 0) return;

        if (Ayar.TopluIstekKullan && istekler.Count > 1)
        {
            try
            {
                using var d = await fiix.SendAsync(s, new { _maCn = "BatchRequest", clientVersion = ClientVersion, requests = istekler.Select(x => x.Istek).ToArray() }, ct);
                if (d.RootElement.TryGetProperty("responses", out var yanitlar) && yanitlar.ValueKind == JsonValueKind.Array
                    && yanitlar.GetArrayLength() == istekler.Count
                    && !yanitlar.EnumerateArray().Any(r => r.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object))
                    return;
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
            {
                logger.LogInformation(ex, "Muayene etiketleri toplu gönderilemedi; tek tek denenecek");
            }
            // yarım kalmış olabilir: kalanları yeniden hesapla (iki kez eklenmesin)
            try { istekler = await HesaplaAsync(); }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
            {
                uyarilar.Add($"Muayene sonuç adları yazılamadı ({Aciklama(ex)}).");
                return;
            }
        }

        var hata = 0;
        string? sonHata = null;
        foreach (var (_, istek) in istekler)
        {
            try { using var _d = await fiix.SendAsync(s, istek, ct); }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
            {
                hata++;
                sonHata = Aciklama(ex);
            }
        }
        if (hata > 0)
            uyarilar.Add($"Muayene sonuç adlarından {hata} tanesi yazılamadı; Fiix'te Pass/Fail görünebilir ({sonHata}).");
    }

    private static long? NesneId(JsonElement yanit)
        => yanit.ValueKind == JsonValueKind.Object && yanit.TryGetProperty("object", out var o) && o.ValueKind == JsonValueKind.Object
            ? FiixJson.Long(o, "id") : null;

    // =====================================================================
    // Eşleştirme yardımcıları (form + Excel)
    // =====================================================================

    public static FiixUser? KullaniciBul(IEnumerable<FiixUser> liste, string? metin)
    {
        var n = TurkceMetin.Normallestir(metin);
        if (n.Length == 0) return null;
        var l = liste as IList<FiixUser> ?? liste.ToList();
        if (long.TryParse(n, out var id) && l.FirstOrDefault(u => u.Id == id) is { } byId) return byId;
        var tam = l.Where(u => TurkceMetin.Normallestir(u.Name) == n).ToList();
        if (tam.Count == 1) return tam[0];
        if (tam.Count > 1) return null;
        var icerir = l.Where(u => TurkceMetin.Normallestir(u.Name).Contains(n)).ToList();
        return icerir.Count == 1 ? icerir[0] : null;
    }

    /// <summary>Türkçe adla ya da Fiix'teki orijinal adla (ya da id ile) eşleştirir.</summary>
    public static FiixDeger? SecenekBul(IEnumerable<FiixDeger> liste, string? metin)
    {
        var n = TurkceMetin.Normallestir(metin);
        if (n.Length == 0) return null;
        var l = liste as IList<FiixDeger> ?? liste.ToList();
        return l.FirstOrDefault(x => TurkceMetin.Normallestir(x.Ad) == n)
               ?? l.FirstOrDefault(x => TurkceMetin.Normallestir(x.Orijinal) == n)
               ?? (long.TryParse(n, out var id) ? l.FirstOrDefault(x => x.Id == id) : null);
    }

    public static GorevTuru? GorevTuruBul(IEnumerable<GorevTuru> liste, string? metin)
    {
        var n = TurkceMetin.Normallestir(metin);
        if (n.Length == 0) return null;
        var l = liste.ToList();
        return l.FirstOrDefault(x => TurkceMetin.Normallestir(x.Ad) == n)
               ?? l.FirstOrDefault(x => TurkceMetin.Normallestir(x.Ad).StartsWith(n, StringComparison.Ordinal))
               ?? (int.TryParse(n, out var d) ? l.FirstOrDefault(x => x.Deger == d) : null);
    }

    /// <summary>Kod ya da ad ile varlık (önce kod). <paramref name="altinda"/> verilirse yalnızca onun altındakiler.</summary>
    public static (VarlikDugumu? Dugum, string? Hata) VarlikBul(HavaKacakVarlikServisi.Agac agac, string? metin, long? altinda = null)
    {
        var n = TurkceMetin.Normallestir(metin);
        if (n.Length == 0) return (null, null);

        IEnumerable<VarlikDugumu> aday = agac.Dugumler;
        if (altinda is long a)
        {
            // Kısım verilirse (birleşik kısımlarda: Soğuk YM = birkaç Fiix düğümü) kısmın tüm düğümlerinin altında aranır
            var kisim = agac.KisimBul(a);
            aday = kisim is not null
                ? aday.Where(d => agac.KisimAltinda(d.Id, kisim))
                : aday.Where(d => d.Id != a && agac.Yol(d.Id).Any(y => y.Id == a));
        }
        var liste = aday.ToList();

        var kodla = liste.Where(d => TurkceMetin.Normallestir(d.Kod) == n).ToList();
        var bulunan = kodla.Count > 0 ? kodla : liste.Where(d => TurkceMetin.Normallestir(d.Ad) == n).ToList();
        if (bulunan.Count == 0 && long.TryParse(n, out var id) && liste.FirstOrDefault(d => d.Id == id) is { } byId)
            bulunan.Add(byId);

        return bulunan.Count switch
        {
            1 => (bulunan[0], null),
            0 => (null, $"\"{metin}\" Fiix'te bulunamadı"),
            _ => (null, $"\"{metin}\" birden fazla kayıtla eşleşti ({string.Join(" / ", bulunan.Take(3).Select(d => agac.GorunenYol(d.Id)))}); kodunu yazın")
        };
    }

    // =====================================================================
    // Diğer yardımcılar
    // =====================================================================

    private static Dictionary<string, object?> Birlestir(Dictionary<string, object?> a, Dictionary<string, object?> b)
    {
        var sonuc = new Dictionary<string, object?>(a);
        foreach (var (k, v) in b) sonuc[k] = v;
        return sonuc;
    }

    private async Task<long?> VarlikSitesiAsync(FiixConnection s, long varlikId, CancellationToken ct)
    {
        var f = new object[] { new { ql = "id = ?", parameters = new object[] { varlikId } } };
        using var d = await fiix.SendAsync(s, FiixService.Find("Asset", "id, intSiteID", 1, f), ct);
        return d.RootElement.TryGetProperty("objects", out var objs) && objs.ValueKind == JsonValueKind.Array && objs.GetArrayLength() > 0
               && FiixJson.Long(objs[0], "intSiteID") is long site and not 0 ? site : null;
    }

    private async Task<FiixConnection> FiixAyariAsync()
    {
        var s = await fiix.GetSettingsAsync();
        if (s is null || string.IsNullOrEmpty(s.ProtectedSecret))
            throw new FiixApiException("Fiix bağlantısı tanımlı değil (Yönetim → Fiix bağlantısı).");
        if (!s.IsEnabled)
            throw new FiixApiException("Fiix entegrasyonu kapalı (Yönetim → Fiix bağlantısı).");
        return s;
    }

    private static FiixDeger? IlkEslesen(IEnumerable<FiixDeger> liste, params string[] baslangiclar)
        => liste.FirstOrDefault(x => baslangiclar.Any(b =>
            TurkceMetin.Normallestir(x.Orijinal).StartsWith(b, StringComparison.Ordinal) ||
            TurkceMetin.Normallestir(x.Ad).StartsWith(b, StringComparison.Ordinal)));

    private static double? Sayi(JsonElement e, string ad)
    {
        if (!FiixJson.TryGet(e, ad, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m)) return m;
        return null;
    }

    private static string AlanAdi(string alan) => alan switch
    {
        "intPriorityID" => "Öncelik",
        "intRequestedByUserID" => "Talep eden",
        _ => "Toplam tahmini süre"
    };

    public static string Aciklama(Exception ex) => ex switch
    {
        FiixApiException f => f.Code is null ? f.Message : $"{f.Message} (kod: {f.Code})",
        TaskCanceledException => "zaman aşımı (Fiix yanıt vermedi)",
        HttpRequestException h => $"ağ hatası: {h.Message}",
        JsonException => "Fiix yanıtı çözümlenemedi",
        _ => ex.Message
    };

    private static string? Kisalt(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

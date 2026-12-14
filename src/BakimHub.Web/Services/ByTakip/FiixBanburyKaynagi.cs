using System.Text.Json;
using BakimHub.Web.Data;
using BakimHub.Web.Services.Fiix;
using BYTakip.Core.Metinler;
using BYTakip.Core.OpenWork;
using BYTakip.Infrastructure.IceAktarma;
using BYTakip.Infrastructure.Veri;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services.ByTakip;

/// <summary>Önizleme ekranında gösterilen, BY Takip'e gidecek bir Fiix iş emri.</summary>
public sealed record FiixOnizlemeSatiri(
    int WoKodu,
    string? Makina,
    string? Durum,
    bool Kapali,
    bool BYdeVar,
    string Aciklama,
    string? Tip,
    string? Oncelik,
    DateTime? Olusturma,
    DateTime? Tamamlanma,
    int GorevSayisi);

public sealed class FiixHazirlikSonucu
{
    public required OpenWorkRaporu Rapor { get; init; }
    public List<FiixOnizlemeSatiri> Satirlar { get; } = new();
    public int FiixtenOkunan { get; set; }
    public int GecmisKapaliAtlanan { get; set; }
    public int BanburyDisi { get; set; }
    public int GorevSayisi { get; set; }
    public List<string> Uyarilar { get; } = new();
    public List<string> DesteklenmeyenAlanlar { get; } = new();
    /// <summary>Alınan bakım tipleri (Fiix adlarıyla). Boşsa tip filtresi uygulanmadı.</summary>
    public List<string> AlinanBakimTipleri { get; } = new();
}

public sealed record FiixBakimTipi(long Id, string Ad, string? Renk, int? SistemKodu)
{
    public string Metin => Renk is null ? $"{Ad} (id {Id})" : $"{Ad} (#{Renk}, id {Id})";
}

/// <summary>
/// Fiix CMMS'ten iş emirlerini (ve görevlerini) okuyup BY Takip'in dosya raporlarıyla aynı biçime
/// (<see cref="OpenWorkRaporu"/>) çevirir. Böylece BY Takip'in eşleştirme, tekrar tespiti, olumsuzluk açma,
/// kapanış ve öncelik mantığı hiç değişmeden çalışır.
///
/// Kural (OpenWork raporuyla aynı): Fiix'teki AÇIK iş emirleri + BY Takip'in ZATEN BİLDİĞİ iş emirleri (kapanışları
/// yakalamak için). BY Takip'in hiç görmediği eski/kapalı iş emirleri alınmaz; aksi hâlde ilk senkronda yüzlerce
/// geçmiş iş emri yeni olumsuzluk olarak açılırdı.
/// </summary>
public sealed class FiixBanburyKaynagi(
    FiixService fiix,
    IDbContextFactory<AppDbContext> byDb,
    ILogger<FiixBanburyKaynagi> logger)
{
    private static readonly string[] WoZorunlu = { "id", "strCode", "strDescription" };
    private static readonly string[] WoIstege =
    {
        "intWorkOrderStatusID", "dv_intWorkOrderStatusID", "dv_intPriorityID", "dv_intMaintenanceTypeID",
        "dtmDateCreated", "dtmSuggestedCompletionDate", "dtmDateCompleted", "strCompletionNotes",
        "strAssets", "strAssignedUsers", "dv_intCompletedByUserID"
    };
    private static readonly string[] GorevZorunlu = { "id", "intWorkOrderID" };
    private static readonly string[] GorevIstege =
    {
        "strDescription", "dv_intAssignedToUserID", "dv_intAssetID", "dv_intCompletedByUserID", "dtmDateCompleted"
    };

    /// <summary>Fiix'teki tüm bakım tiplerini (MaintenanceType) getirir.</summary>
    public async Task<List<FiixBakimTipi>> BakimTipleriAsync(CancellationToken ct = default)
    {
        var ayar = await fiix.GetSettingsAsync()
                   ?? throw new FiixApiException("Fiix bağlantısı tanımlı değil (Yönetim → Fiix bağlantısı).");
        var (liste, _, _) = await fiix.FindAllWithFallbackAsync(ayar, "MaintenanceType",
            new[] { "id" }, new[] { "strName", "strColor", "intSysCode" }, ct: ct);
        return liste
            .Select(t => new FiixBakimTipi(FiixJson.Long(t, "id") ?? 0, FiixJson.Str(t, "strName") ?? "?",
                FiixJson.Str(t, "strColor")?.TrimStart('#').ToUpperInvariant(), (int?)FiixJson.Long(t, "intSysCode")))
            .Where(t => t.Id != 0)
            .OrderBy(t => t.Ad)
            .ToList();
    }

    /// <summary>
    /// Ayardaki değerleri (virgülle ayrılmış: renk kodu "74BC50", ad "Düzeltici Bakım" ya da id) Fiix bakım tipleriyle
    /// eşleştirir. Hiçbiri eşleşmezse Fiix'teki tipleri listeleyen bir hata verir (sessizce tüm tipleri çekmez).
    /// </summary>
    public async Task<List<FiixBakimTipi>> BakimTipleriniCozAsync(string? tanim, CancellationToken ct = default)
    {
        var parcalar = (tanim ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parcalar.Length == 0) return new();

        var tipler = await BakimTipleriAsync(ct);
        var tr = new System.Globalization.CultureInfo("tr-TR");
        var eslesen = tipler.Where(t => parcalar.Any(p =>
                string.Equals(p.TrimStart('#'), t.Renk, StringComparison.OrdinalIgnoreCase)
                || string.Compare(p, t.Ad, tr, System.Globalization.CompareOptions.IgnoreCase) == 0
                || p == t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();
        if (eslesen.Count == 0)
            throw new FiixApiException($"\"{tanim}\" hiçbir Fiix bakım tipiyle eşleşmedi. Fiix'teki tipler: "
                                       + string.Join(" · ", tipler.Select(t => t.Metin)));
        return eslesen;
    }

    /// <param name="degisenlerSonrasi">Null ise tüm iş emirleri; değilse yalnızca bu zamandan sonra değişenler.</param>
    /// <param name="bakimTipleri">Alınacak bakım tipleri (renk kodu / ad / id). Boşsa tüm tipler.</param>
    public async Task<FiixHazirlikSonucu> HazirlaAsync(DateTime? degisenlerSonrasi, string? bakimTipleri, CancellationToken ct = default)
    {
        var ayar = await fiix.GetSettingsAsync();
        if (ayar is null || string.IsNullOrEmpty(ayar.ProtectedSecret))
            throw new FiixApiException("Fiix bağlantısı tanımlı değil (Yönetim → Fiix bağlantısı).");
        if (!ayar.IsEnabled)
            throw new FiixApiException("Fiix entegrasyonu kapalı (Yönetim → Fiix bağlantısı).");

        var sonuc = new FiixHazirlikSonucu
        {
            Rapor = new OpenWorkRaporu { Tur = RaporTuru.FiixApi, RaporZamani = DateTime.Now }
        };

        // 1) İş emirleri: yalnızca seçili bakım tipleri (ör. Düzeltici Bakım) ve gerekiyorsa son senkrondan beri değişenler
        var tipler = await BakimTipleriniCozAsync(bakimTipleri, ct);
        sonuc.AlinanBakimTipleri.AddRange(tipler.Select(t => t.Metin));

        var kosullar = new List<string>();
        var parametreler = new List<object>();
        if (degisenlerSonrasi is not null)
        {
            kosullar.Add("dtmDateLastModified >= ?");
            parametreler.Add(FiixJson.ToFiltreTarihi(degisenlerSonrasi.Value));
        }
        if (tipler.Count > 0)
        {
            kosullar.Add($"intMaintenanceTypeID IN ({string.Join(",", tipler.Select(_ => "?"))})");
            parametreler.AddRange(tipler.Select(t => (object)t.Id));
        }
        object[]? filtre = kosullar.Count == 0
            ? null
            : new object[] { new { ql = string.Join(" AND ", kosullar), parameters = parametreler.ToArray() } };
        var (isEmirleri, woDestek, woEksik) = await fiix.FindAllWithFallbackAsync(ayar, "WorkOrder", WoZorunlu, WoIstege, filtre, ct: ct);
        sonuc.FiixtenOkunan = isEmirleri.Count;
        sonuc.DesteklenmeyenAlanlar.AddRange(woEksik.Select(f => "WorkOrder." + f));

        // Durum adı "dv_" ile gelmiyorsa durum tablosundan çöz
        Dictionary<long, string>? durumAdlari = null;
        if (!woDestek.Contains("dv_intWorkOrderStatusID") && woDestek.Contains("intWorkOrderStatusID"))
        {
            var durumlar = await fiix.FindAllAsync(ayar, "WorkOrderStatus", "id, strName", ct: ct);
            durumAdlari = durumlar
                .Select(d => (Id: FiixJson.Long(d, "id"), Ad: FiixJson.Str(d, "strName")))
                .Where(x => x.Id is not null && x.Ad is not null)
                .ToDictionary(x => x.Id!.Value, x => x.Ad!);
        }

        // 2) BY Takip'in bildiği iş emirleri
        await using var db = await byDb.CreateDbContextAsync(ct);
        var bilinen = (await db.IsEmirleri.Where(w => w.WoKodu != null).Select(w => w.WoKodu!.Value).ToListAsync(ct)).ToHashSet();

        // 3) Hangi iş emirleri BY Takip'e gidecek?
        var hedefler = new List<(JsonElement Wo, long Id, int Kod, string? Durum, bool Kapali)>();
        foreach (var w in isEmirleri)
        {
            var id = FiixJson.Long(w, "id");
            if (id is null || !int.TryParse(FiixJson.Str(w, "strCode"), out var kod)) continue;

            var durum = FiixJson.Str(w, "dv_intWorkOrderStatusID");
            if (durum is null && durumAdlari is not null && FiixJson.Long(w, "intWorkOrderStatusID") is long sid)
                durumAdlari.TryGetValue(sid, out durum);

            var kapali = KapaliDurumMu(durum);
            if (kapali && !bilinen.Contains(kod))
            {
                sonuc.GecmisKapaliAtlanan++;
                continue;
            }
            hedefler.Add((w, id.Value, kod, durum, kapali));
        }

        // 4) Görevler (OpenWork raporundaki "Tasks" bölümü): ekipman, atanan, tamamlayan
        var gorevler = new Dictionary<long, List<JsonElement>>();
        if (hedefler.Count > 0)
        {
            try
            {
                var enKucuk = hedefler.Min(h => h.Id);
                var gFiltre = new object[] { new { ql = "intWorkOrderID >= ?", parameters = new object[] { enKucuk } } };
                var (liste, _, gEksik) = await fiix.FindAllWithFallbackAsync(ayar, "WorkOrderTask", GorevZorunlu, GorevIstege, gFiltre, maxTotal: 20000, ct: ct);
                sonuc.DesteklenmeyenAlanlar.AddRange(gEksik.Select(f => "WorkOrderTask." + f));
                var hedefIdleri = hedefler.Select(h => h.Id).ToHashSet();
                foreach (var g in liste)
                {
                    if (FiixJson.Long(g, "intWorkOrderID") is not long wid || !hedefIdleri.Contains(wid)) continue;
                    if (!gorevler.TryGetValue(wid, out var l)) gorevler[wid] = l = new List<JsonElement>();
                    l.Add(g);
                }
                sonuc.GorevSayisi = gorevler.Sum(x => x.Value.Count);
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException)
            {
                sonuc.Uyarilar.Add($"Görevler okunamadı, iş emirleri görevsiz aktarılacak: {ex.Message}");
                logger.LogWarning(ex, "Fiix görevleri okunamadı");
            }
        }

        // 5) OpenWorkRaporu satırları
        var bugun = DateTime.Today;
        foreach (var (w, id, kod, durum, kapali) in hedefler)
        {
            var satir = new OpenWorkSatiri
            {
                WoKodu = kod,
                Aciklama = FiixJson.Str(w, "strDescription") ?? "",
                Durum = durum,
                Oncelik = FiixJson.Str(w, "dv_intPriorityID"),
                Tip = FiixJson.Str(w, "dv_intMaintenanceTypeID"),
                OlusturmaTarihi = FiixJson.Date(w, "dtmDateCreated"),
                TerminTarihi = FiixJson.Date(w, "dtmSuggestedCompletionDate"),
                TamamlamaNotu = FiixJson.Str(w, "strCompletionNotes"),
                VarlikAlani = IlkSatir(FiixJson.Str(w, "strAssets"))
            };
            if (kapali)
            {
                satir.ArizaBitisi = FiixJson.Date(w, "dtmDateCompleted");
                satir.Bakimci = FiixJson.Str(w, "dv_intCompletedByUserID");
            }
            else if (satir.TerminTarihi is { } termin && termin.Date < bugun)
            {
                satir.GecikmeGun = (bugun - termin.Date).Days;
            }

            if (gorevler.TryGetValue(id, out var gl))
            {
                foreach (var g in gl)
                {
                    satir.Gorevler.Add(new OpenWorkGorevi
                    {
                        Aciklama = FiixJson.Str(g, "strDescription"),
                        AtananKisi = FiixJson.Str(g, "dv_intAssignedToUserID"),
                        Varlik = FiixJson.Str(g, "dv_intAssetID"),
                        TamamlayanKisi = FiixJson.Str(g, "dv_intCompletedByUserID"),
                        TamamlanmaTarihi = FiixJson.Date(g, "dtmDateCompleted")
                    });
                }
            }
            else if (FiixJson.Str(w, "strAssignedUsers") is { } atanan)
            {
                // Görev yoksa iş emrinin atananlarını tek görev gibi taşı
                satir.Gorevler.Add(new OpenWorkGorevi
                {
                    AtananKisi = atanan,
                    Varlik = satir.VarlikAlani,
                    TamamlayanKisi = satir.Bakimci,
                    TamamlanmaTarihi = satir.ArizaBitisi
                });
            }

            sonuc.Rapor.IsEmirleri.Add(satir);

            var makina = MakinaKodu.Normallestir(satir.Varlik)
                         ?? OpenWorkAciklamaAyristirici.Ayristir(satir.Aciklama).Makina;
            if (!MakinaKodu.BanburyMi(makina)) sonuc.BanburyDisi++;
            else
                sonuc.Satirlar.Add(new FiixOnizlemeSatiri(kod, makina, durum, kapali, bilinen.Contains(kod),
                    satir.Aciklama, satir.Tip, satir.Oncelik, satir.OlusturmaTarihi, satir.ArizaBitisi, satir.Gorevler.Count));
        }

        sonuc.Satirlar.Sort((a, b) => b.WoKodu.CompareTo(a.WoKodu));
        return sonuc;
    }

    /// <summary>BY Takip ile aynı kural: kapalı/tamamlandı/iptal durumları.</summary>
    public static bool KapaliDurumMu(string? durum)
    {
        var d = TurkceMetin.Normallestir(durum);
        return d.StartsWith("clos") || d.StartsWith("complet") || d.StartsWith("cancel") || d.StartsWith("kapa") || d.StartsWith("tamam");
    }

    private static string? IlkSatir(string? s)
        => s?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}

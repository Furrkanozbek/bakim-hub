using System.Globalization;
using System.Text;
using System.Text.Json;
using BakimHub.Web.Data;
using BakimHub.Web.Services.Fiix;
using BYTakip.Core.Metinler;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services.HavaKacak;

public sealed record FiixSecenek(long Id, string Ad);

public sealed record YuklenenFoto(string DosyaAdi, string IcerikTuru, byte[] Icerik);

public sealed record BildirimIstegi(
    string? IstemciAnahtari,
    long VarlikId,
    KacakSiddeti Siddet,
    KacakNoktasi Nokta,
    string? Aciklama,
    string? BildirenAdi,
    string? BildirenTelefon,
    bool QrIleAcildi,
    IReadOnlyList<YuklenenFoto> Fotolar,
    string? HubKullaniciId,
    string? HubKullaniciAdi,
    string? HubGorunenAd,
    string? IpAdresi);

public sealed record BildirimSonucu(bool Basarili, string Mesaj, int? KayitNo = null, string? IsEmriKodu = null,
    HavaKacakDurumu? Durum = null);

public sealed record HavaKacakOzeti(int Bugun, int Son30Gun, int Bekleyen, int Buyuk30Gun);

/// <summary>Fiix'e otomatik gönderimde kullanılacak (ayar ya da otomatik bulunan) kimlikler.</summary>
public sealed record HavaKacakFiixHedefi(FiixSecenek BakimTipi, FiixSecenek Durum);

/// <summary>
/// Hava kaçak bildirimlerini kaydeder ve Fiix'te Düzeltici Bakım iş emri olarak açar:
///   1) WorkOrder (AddRequest) → 2) WorkOrderAsset (varlık bağlama) → 3) fotoğraflar (api/upload, WORK_ORDER_INFO).
/// Her adımın sonucu kayda yazılır; yarım kalan adımlar <see cref="HavaKacakYenidenDeneyici"/> ile tekrar denenir
/// (iş emri iki kez açılmaz). Fiix'e ulaşılamasa da bildirim kaybolmaz.
/// </summary>
public sealed class HavaKacakServisi(
    IDbContextFactory<HubDbContext> dbFactory,
    FiixService fiix,
    FiixWorkOrderService isEmirleri,
    HavaKacakVarlikServisi varliklar,
    AuditService audit,
    IWebHostEnvironment env,
    ILogger<HavaKacakServisi> logger)
{
    public const int EnFazlaFoto = 4;
    public const long EnBuyukFotoBoyutu = 7 * 1024 * 1024; // 4 × 7 MB < sunucunun 30 MB istek sınırı
    public const int EnFazlaDeneme = 6;

    private static readonly SemaphoreSlim GonderimKilidi = new(1, 1);
    private static readonly CultureInfo Tr = new("tr-TR");

    private (DateTime Zaman, HavaKacakFiixHedefi Hedef)? _hedefOnbellek;
    private (DateTime Zaman, List<FiixUser> Liste)? _kullanicilar;

    private string FotoKlasoru(int id) => Path.Combine(env.ContentRootPath, "App_Data", "hava-kacak", "fotolar", id.ToString(CultureInfo.InvariantCulture));

    // =====================================================================
    // Ayarlar
    // =====================================================================

    public async Task<HavaKacakAyari> AyarAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.HavaKacakAyarlari.AsNoTracking().OrderBy(a => a.Id).FirstOrDefaultAsync() ?? new HavaKacakAyari();
    }

    public async Task AyarKaydetAsync(HavaKacakAyari m, string? kullanici)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var e = await db.HavaKacakAyarlari.OrderBy(a => a.Id).FirstOrDefaultAsync();
        if (e is null)
        {
            e = new HavaKacakAyari();
            db.HavaKacakAyarlari.Add(e);
        }
        var kategoriDegisti = (e.KategoriIdleri ?? "") != (m.KategoriIdleri ?? "");

        e.Aktif = m.Aktif;
        e.BakimTipiId = m.BakimTipiId;
        e.DurumId = m.DurumId;
        e.OncelikKucukId = m.OncelikKucukId;
        e.OncelikOrtaId = m.OncelikOrtaId;
        e.OncelikBuyukId = m.OncelikBuyukId;
        e.KategoriIdleri = string.IsNullOrWhiteSpace(m.KategoriIdleri) ? null : m.KategoriIdleri.Trim();
        e.GirisZorunlu = m.GirisZorunlu;
        e.GunlukLimit = Math.Clamp(m.GunlukLimit, 1, 300);
        e.GenelAdres = string.IsNullOrWhiteSpace(m.GenelAdres) ? null : m.GenelAdres.Trim().TrimEnd('/');
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = kullanici;
        await db.SaveChangesAsync();

        _hedefOnbellek = null;
        await audit.LogAsync(AuditAction.IntegrationSettingsUpdated, null, kullanici, details: "Hava kaçak formu ayarları güncellendi");
        if (kategoriDegisti) _ = Task.Run(() => varliklar.YenileAsync());
    }

    // ---------------- Fiix seçenek listeleri (ayarlar ekranı) ----------------

    public async Task<List<FiixSecenek>> BakimTipleriAsync(CancellationToken ct = default)
    {
        var s = await FiixAyariAsync();
        var (liste, _, _) = await fiix.FindAllWithFallbackAsync(s, "MaintenanceType", new[] { "id", "strName" }, Array.Empty<string>(), ct: ct);
        return Secenekler(liste);
    }

    public async Task<List<FiixSecenek>> DurumlarAsync(CancellationToken ct = default)
        => (await isEmirleri.GetStatusesAsync(ct)).Select(d => new FiixSecenek(d.Id, d.Name)).ToList();

    public async Task<List<FiixSecenek>> OnceliklerAsync(CancellationToken ct = default)
    {
        var s = await FiixAyariAsync();
        var (liste, destek, _) = await fiix.FindAllWithFallbackAsync(s, "Priority", new[] { "id", "strName" }, new[] { "intOrder" }, ct: ct);
        return liste
            .OrderBy(p => destek.Contains("intOrder") ? FiixJson.Long(p, "intOrder") ?? 0 : 0)
            .Select(p => new FiixSecenek(FiixJson.Long(p, "id") ?? 0, FiixJson.Str(p, "strName") ?? "?"))
            .Where(p => p.Id != 0)
            .ToList();
    }

    /// <summary>Ayardaki ya da (ayar boşsa) adından bulunan bakım tipi ve başlangıç durumu.</summary>
    public async Task<HavaKacakFiixHedefi> FiixHedefiAsync(HavaKacakAyari ayar, CancellationToken ct = default)
    {
        if (_hedefOnbellek is { } o && DateTime.UtcNow - o.Zaman < TimeSpan.FromHours(6)) return o.Hedef;

        var tipler = await BakimTipleriAsync(ct);
        var tip = ayar.BakimTipiId is long tid
            ? tipler.FirstOrDefault(t => t.Id == tid) ?? new FiixSecenek(tid, $"id {tid}")
            : IlkEslesen(tipler, "duzeltici", "corrective")
              ?? throw new FiixApiException("Fiix'te \"Düzeltici Bakım\" bakım tipi bulunamadı; Hava kaçak → Ayarlar'dan bakım tipini seçin.");

        var durumlar = await DurumlarAsync(ct);
        var durum = ayar.DurumId is long did
            ? durumlar.FirstOrDefault(d => d.Id == did) ?? new FiixSecenek(did, $"id {did}")
            : IlkEslesen(durumlar, "request", "talep", "istek") ?? IlkEslesen(durumlar, "open", "acik")
              ?? throw new FiixApiException("Yeni iş emri için Fiix durumu bulunamadı; Hava kaçak → Ayarlar'dan başlangıç durumunu seçin.");

        var hedef = new HavaKacakFiixHedefi(tip, durum);
        _hedefOnbellek = (DateTime.UtcNow, hedef);
        return hedef;
    }

    private static FiixSecenek? IlkEslesen(IEnumerable<FiixSecenek> liste, params string[] baslangiclar)
        => liste.FirstOrDefault(x => baslangiclar.Any(b => TurkceMetin.Normallestir(x.Ad).StartsWith(b, StringComparison.Ordinal)));

    private static List<FiixSecenek> Secenekler(IEnumerable<JsonElement> liste)
        => liste.Select(e => new FiixSecenek(FiixJson.Long(e, "id") ?? 0, FiixJson.Str(e, "strName") ?? "?"))
            .Where(x => x.Id != 0)
            .OrderBy(x => x.Ad, StringComparer.Create(Tr, true))
            .ToList();

    // =====================================================================
    // Bildirim al
    // =====================================================================

    public async Task<BildirimSonucu> BildirAsync(BildirimIstegi istek, CancellationToken ct = default)
    {
        var ayar = await AyarAsync();
        if (!ayar.Aktif)
            return new(false, "Hava kaçak bildirimi şu an kapalı. Lütfen bakım ekibine telefonla bildirin.");
        if (ayar.GirisZorunlu && istek.HubKullaniciId is null)
            return new(false, "Bildirim için Bakım Hub hesabınızla giriş yapmanız gerekiyor.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Aynı form iki kez gönderildiyse (ağ kesintisi, çift dokunma) ilk kayıt döner
        var anahtar = Kisalt(istek.IstemciAnahtari?.Trim(), 64);
        if (!string.IsNullOrEmpty(anahtar))
        {
            var onceki = await db.HavaKacakBildirimleri.AsNoTracking().FirstOrDefaultAsync(b => b.IstemciAnahtari == anahtar, ct);
            if (onceki is not null) return Sonuc(onceki);
        }

        var bugunUtc = DateTime.Today.ToUniversalTime();
        if (await db.HavaKacakBildirimleri.CountAsync(b => b.Zaman >= bugunUtc, ct) >= ayar.GunlukLimit)
            return new(false, "Bugünkü bildirim sınırına ulaşıldı. Lütfen kaçağı bakım ekibine telefonla bildirin.");

        var agac = await varliklar.AgacAsync(ct);
        var varlik = agac.Bul(istek.VarlikId);
        if (varlik is null)
            return new(false, "Seçilen ekipman bulunamadı. Listeden tekrar seçin.");

        var bildiren = istek.HubKullaniciId is not null && !string.IsNullOrWhiteSpace(istek.HubGorunenAd)
            ? istek.HubGorunenAd!.Trim()
            : istek.BildirenAdi?.Trim();
        if (string.IsNullOrWhiteSpace(bildiren) || bildiren.Length < 3)
            return new(false, "Adınızı ve soyadınızı yazın.");
        if (istek.Fotolar.Count > EnFazlaFoto)
            return new(false, $"En fazla {EnFazlaFoto} fotoğraf eklenebilir.");

        var kayit = new HavaKacakBildirimi
        {
            Zaman = DateTime.UtcNow,
            IstemciAnahtari = string.IsNullOrEmpty(anahtar) ? null : anahtar,
            VarlikId = varlik.Id,
            VarlikAdi = Kisalt(varlik.Ad, 300)!,
            VarlikKodu = Kisalt(varlik.Kod, 100),
            VarlikYolu = Kisalt(agac.YolMetni(varlik.Id), 800),
            Siddet = istek.Siddet,
            KacakNoktasi = istek.Nokta,
            Aciklama = Kisalt(istek.Aciklama?.Trim(), 1000),
            BildirenAdi = Kisalt(bildiren, 150)!,
            BildirenTelefon = Kisalt(istek.BildirenTelefon?.Trim(), 50),
            HubKullaniciId = istek.HubKullaniciId,
            HubKullaniciAdi = istek.HubKullaniciAdi,
            IpAdresi = Kisalt(istek.IpAdresi, 64),
            QrIleAcildi = istek.QrIleAcildi,
            FotoSayisi = istek.Fotolar.Count,
            Durum = HavaKacakDurumu.Bekliyor
        };
        db.HavaKacakBildirimleri.Add(kayit);
        await db.SaveChangesAsync(ct);

        // Fotoğraflar Fiix'e yüklenene kadar diskte bekler (yüklenince silinir)
        if (istek.Fotolar.Count > 0)
        {
            var klasor = FotoKlasoru(kayit.Id);
            Directory.CreateDirectory(klasor);
            for (var i = 0; i < istek.Fotolar.Count; i++)
            {
                var f = istek.Fotolar[i];
                await File.WriteAllBytesAsync(Path.Combine(klasor, $"{i + 1}{Uzanti(f.IcerikTuru)}"), f.Icerik, ct);
            }
        }

        await audit.LogAsync(AuditAction.HavaKacakBildirildi, istek.HubKullaniciId, istek.HubKullaniciAdi ?? bildiren,
            details: $"Hava kaçağı #{kayit.Id}: {KisimAdlari.YoluCevir(kayit.VarlikYolu)} · {HavaKacakMetinleri.Kisa(kayit.Siddet)} · {HavaKacakMetinleri.Of(kayit.KacakNoktasi)}"
                     + (istek.QrIleAcildi ? " · QR" : ""),
            ipAddress: istek.IpAdresi);

        // Fiix'e hemen gönder; olmazsa kayıt kalır ve arka planda tekrar denenir
        var son = await GonderAsync(kayit.Id, ct);
        return Sonuc(son ?? kayit);
    }

    private static BildirimSonucu Sonuc(HavaKacakBildirimi b) => b.FiixIsEmriId is not null
        ? new(true, b.Durum == HavaKacakDurumu.Gonderildi
                ? "İş emri Fiix'te açıldı. Teşekkürler!"
                : "İş emri Fiix'te açıldı; fotoğraflar birazdan eklenecek. Teşekkürler!",
            b.Id, b.FiixIsEmriKodu ?? $"#{b.FiixIsEmriId}", b.Durum)
        : new(true, "Bildiriminiz kaydedildi; Fiix'e bağlantı kurulunca iş emri otomatik açılacak. Teşekkürler!",
            b.Id, null, b.Durum);

    // =====================================================================
    // Fiix'e gönder (ilk gönderim ve tekrar denemeler)
    // =====================================================================

    /// <summary>Kaydın eksik kalan adımlarını Fiix'te tamamlar. Güncel kaydı döner.</summary>
    public async Task<HavaKacakBildirimi?> GonderAsync(int id, CancellationToken ct = default)
    {
        await GonderimKilidi.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var b = await db.HavaKacakBildirimleri.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (b is null || b.Durum == HavaKacakDurumu.Gonderildi) return b;

            b.DenemeSayisi++;
            b.SonDenemeZamani = DateTime.UtcNow;
            var hatalar = new List<string>();

            FiixConnection fiixAyar;
            try { fiixAyar = await FiixAyariAsync(); }
            catch (FiixApiException ex)
            {
                b.Durum = b.FiixIsEmriId is null ? HavaKacakDurumu.Hata : HavaKacakDurumu.KismenGonderildi;
                b.HataMesaji = Kisalt(ex.Message, 1000);
                await db.SaveChangesAsync(ct);
                return b;
            }

            // 1) İş emri
            if (b.FiixIsEmriId is null)
            {
                try
                {
                    await IsEmriAcAsync(fiixAyar, b, ct);
                    await db.SaveChangesAsync(ct); // iş emri id'si hemen kalıcı olsun: tekrar denemede ikinci iş emri açılmaz
                }
                catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
                {
                    hatalar.Add($"İş emri açılamadı: {Aciklama(ex)}");
                    logger.LogWarning(ex, "Hava kaçak #{Id}: Fiix iş emri açılamadı", b.Id);
                }
            }

            // 2) Varlık bağlantısı
            if (b.FiixIsEmriId is long woId && !b.VarlikBaglandi)
            {
                try
                {
                    var obj = new Dictionary<string, object?>
                    {
                        ["className"] = "WorkOrderAsset",
                        ["intWorkOrderID"] = woId,
                        ["intAssetID"] = b.VarlikId
                    };
                    using var _ = await fiix.SendAsync(fiixAyar, FiixService.Add("WorkOrderAsset", obj), ct);
                    b.VarlikBaglandi = true;
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
                {
                    hatalar.Add($"Ekipman iş emrine bağlanamadı: {Aciklama(ex)}");
                    logger.LogWarning(ex, "Hava kaçak #{Id}: WorkOrderAsset eklenemedi", b.Id);
                }
            }

            // 3) Fotoğraflar → iş emrinin Dosyalar sekmesi
            if (b.FiixIsEmriId is long woId2 && b.FotoSayisi > 0 && !b.FotolarYuklendi)
            {
                try
                {
                    var dosyalar = FotolariOku(b.Id);
                    if (dosyalar.Count == 0)
                    {
                        hatalar.Add("Fotoğraf dosyaları sunucuda bulunamadı.");
                    }
                    else
                    {
                        using var _ = await fiix.UploadFilesAsync(fiixAyar, "WORK_ORDER_INFO", woId2, dosyalar, ct);
                        b.FotolarYuklendi = true;
                        await db.SaveChangesAsync(ct);
                        FotolariSil(b.Id);
                    }
                }
                catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException or IOException)
                {
                    hatalar.Add($"Fotoğraflar yüklenemedi: {Aciklama(ex)}");
                    logger.LogWarning(ex, "Hava kaçak #{Id}: fotoğraflar Fiix'e yüklenemedi", b.Id);
                }
            }

            var tamam = b.FiixIsEmriId is not null && b.VarlikBaglandi && (b.FotoSayisi == 0 || b.FotolarYuklendi);
            b.Durum = tamam ? HavaKacakDurumu.Gonderildi
                : b.FiixIsEmriId is null ? HavaKacakDurumu.Hata
                : HavaKacakDurumu.KismenGonderildi;
            b.HataMesaji = hatalar.Count == 0 ? null : Kisalt(string.Join(" · ", hatalar), 1000);
            await db.SaveChangesAsync(ct);

            if (tamam)
                await audit.LogAsync(AuditAction.FiixWorkOrderUpdated, b.HubKullaniciId, b.HubKullaniciAdi ?? b.BildirenAdi,
                    details: $"Hava kaçağı #{b.Id} → Fiix iş emri {b.FiixIsEmriKodu ?? b.FiixIsEmriId?.ToString()} açıldı ({b.VarlikAdi})");
            return b;
        }
        finally
        {
            GonderimKilidi.Release();
        }
    }

    private async Task IsEmriAcAsync(FiixConnection fiixAyar, HavaKacakBildirimi b, CancellationToken ct)
    {
        var ayar = await AyarAsync();
        var hedef = await FiixHedefiAsync(ayar, ct);
        var damga = Damga(b.Id);

        // Önceki denemede iş emri açılmış ama yanıt alınamamışsa ikinci kez açma
        if (b.DenemeSayisi > 1 && await DamgaliIsEmriniBulAsync(fiixAyar, damga, ct) is { } mevcut)
        {
            (b.FiixIsEmriId, b.FiixIsEmriKodu) = mevcut;
            return;
        }

        var agac = await varliklar.AgacAsync(ct);
        var siteId = agac.Bul(b.VarlikId)?.SiteId
                     ?? agac.Yol(b.VarlikId).LastOrDefault(d => d.Tur == VarlikTuru.Tesis)?.Id
                     ?? await VarlikSitesiAsync(fiixAyar, b.VarlikId, ct)
                     ?? throw new FiixApiException("Seçilen ekipmanın Fiix'te tesis (site) bilgisi yok; iş emri açılamaz.");

        long? oncelik = b.Siddet switch
        {
            KacakSiddeti.Kucuk => ayar.OncelikKucukId,
            KacakSiddeti.Orta => ayar.OncelikOrtaId,
            KacakSiddeti.Buyuk => ayar.OncelikBuyukId,
            _ => null
        };
        var talepEden = b.HubKullaniciId is null ? null : await FiixKullanicisiAsync(b.BildirenAdi, ct);

        var temel = new Dictionary<string, object?>
        {
            ["className"] = "WorkOrder",
            ["strDescription"] = IsEmriAciklamasi(b, damga),
            ["intSiteID"] = siteId,
            ["intWorkOrderStatusID"] = hedef.Durum.Id,
            ["intMaintenanceTypeID"] = hedef.BakimTipi.Id
        };
        var tam = new Dictionary<string, object?>(temel);
        if (oncelik is not null) tam["intPriorityID"] = oncelik;
        if (talepEden is not null) tam["intRequestedByUserID"] = talepEden;
        else
        {
            tam["strNameUserGuest"] = Kisalt(b.BildirenAdi, 100);
            if (!string.IsNullOrWhiteSpace(b.BildirenTelefon)) tam["strPhoneUserGuest"] = b.BildirenTelefon;
        }

        JsonDocument yanit;
        try
        {
            yanit = await fiix.SendAsync(fiixAyar, FiixService.Add("WorkOrder", tam, "id, strCode"), ct);
        }
        catch (FiixApiException ex) when (tam.Count > temel.Count)
        {
            // Bazı Fiix kurulumlarında misafir/öncelik alanları API kullanıcısına kapalı olabilir: zorunlu alanlarla tekrar dene
            // (bildiren bilgisi açıklamada zaten var).
            logger.LogWarning(ex, "Hava kaçak #{Id}: iş emri tüm alanlarla açılamadı, zorunlu alanlarla deneniyor", b.Id);
            yanit = await fiix.SendAsync(fiixAyar, FiixService.Add("WorkOrder", temel, "id, strCode"), ct);
        }

        using (yanit)
        {
            var nesne = yanit.RootElement.TryGetProperty("object", out var o) ? o : default;
            b.FiixIsEmriId = nesne.ValueKind == JsonValueKind.Object ? FiixJson.Long(nesne, "id") : null;
            b.FiixIsEmriKodu = nesne.ValueKind == JsonValueKind.Object ? FiixJson.Str(nesne, "strCode") : null;
        }
        if (b.FiixIsEmriId is null)
            throw new FiixApiException("Fiix iş emrini kaydetti ancak id döndürmedi.");

        if (b.FiixIsEmriKodu is null)
        {
            // Kod, kayıttan sonra üretiliyor olabilir: bir kez geri oku
            try
            {
                var f = new object[] { new { ql = "id = ?", parameters = new object[] { b.FiixIsEmriId } } };
                using var d = await fiix.SendAsync(fiixAyar, FiixService.Find("WorkOrder", "id, strCode", 1, f), ct);
                if (d.RootElement.TryGetProperty("objects", out var objs) && objs.ValueKind == JsonValueKind.Array && objs.GetArrayLength() > 0)
                    b.FiixIsEmriKodu = FiixJson.Str(objs[0], "strCode");
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException)
            {
                logger.LogInformation(ex, "Hava kaçak #{Id}: iş emri kodu okunamadı", b.Id);
            }
        }
    }

    private static string Damga(int id) => $"Bakım Hub hava kaçak kaydı #{id}";

    private static string IsEmriAciklamasi(HavaKacakBildirimi b, string damga)
    {
        var sb = new StringBuilder();
        sb.Append("HAVA KAÇAĞI · ").Append(b.VarlikAdi).Append(" · ").Append(HavaKacakMetinleri.Kisa(b.Siddet)).AppendLine();
        if (!string.IsNullOrWhiteSpace(b.VarlikYolu)) sb.Append("Yer: ").AppendLine(b.VarlikYolu);
        sb.Append("Kaçak noktası: ").AppendLine(HavaKacakMetinleri.Of(b.KacakNoktasi));
        sb.Append("Şiddet: ").AppendLine(HavaKacakMetinleri.Uzun(b.Siddet));
        if (!string.IsNullOrWhiteSpace(b.Aciklama)) sb.Append("Açıklama: ").AppendLine(b.Aciklama);
        sb.Append("Bildiren: ").Append(b.BildirenAdi);
        if (!string.IsNullOrWhiteSpace(b.BildirenTelefon)) sb.Append(" (").Append(b.BildirenTelefon).Append(')');
        sb.AppendLine();
        if (b.FotoSayisi > 0) sb.Append("Fotoğraf: ").Append(b.FotoSayisi).AppendLine(" adet (Dosyalar sekmesinde)");
        sb.Append("— ").Append(damga).Append(b.QrIleAcildi ? " · QR" : "")
          .Append(" · ").Append(DateTime.SpecifyKind(b.Zaman, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm", Tr));
        return sb.ToString();
    }

    private async Task<(long, string?)?> DamgaliIsEmriniBulAsync(FiixConnection s, string damga, CancellationToken ct)
    {
        try
        {
            var f = new object[] { new { ql = "strDescription LIKE ?", parameters = new object[] { $"%{damga}%" } } };
            using var d = await fiix.SendAsync(s, FiixService.Find("WorkOrder", "id, strCode, strDescription", 5, f), ct);
            if (!d.RootElement.TryGetProperty("objects", out var objs) || objs.ValueKind != JsonValueKind.Array) return null;
            foreach (var o in objs.EnumerateArray())
            {
                // "#12" araması "#123"ü de bulur: açıklamada damganın tam geçtiğini doğrula
                var aciklama = FiixJson.Str(o, "strDescription") ?? "";
                var i = aciklama.IndexOf(damga, StringComparison.Ordinal);
                var sonraki = i >= 0 && i + damga.Length < aciklama.Length ? aciklama[i + damga.Length] : ' ';
                if (i >= 0 && !char.IsDigit(sonraki) && FiixJson.Long(o, "id") is long id)
                    return (id, FiixJson.Str(o, "strCode"));
            }
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogInformation(ex, "Hava kaçak: önceki iş emri araması yapılamadı");
        }
        return null;
    }

    private async Task<long?> VarlikSitesiAsync(FiixConnection s, long varlikId, CancellationToken ct)
    {
        var f = new object[] { new { ql = "id = ?", parameters = new object[] { varlikId } } };
        using var d = await fiix.SendAsync(s, FiixService.Find("Asset", "id, intSiteID", 1, f), ct);
        return d.RootElement.TryGetProperty("objects", out var objs) && objs.ValueKind == JsonValueKind.Array && objs.GetArrayLength() > 0
               && FiixJson.Long(objs[0], "intSiteID") is long site and not 0 ? site : null;
    }

    /// <summary>Hub kullanıcısının görünen adıyla aynı adlı Fiix kullanıcısı ("talep eden" alanı için).</summary>
    private async Task<long?> FiixKullanicisiAsync(string ad, CancellationToken ct)
    {
        try
        {
            if (_kullanicilar is not { } k || DateTime.UtcNow - k.Zaman > TimeSpan.FromHours(6))
                _kullanicilar = k = (DateTime.UtcNow, await isEmirleri.GetUsersAsync(ct));
            var n = TurkceMetin.Normallestir(ad);
            return k.Liste.FirstOrDefault(u => TurkceMetin.Normallestir(u.Name) == n)?.Id;
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogInformation(ex, "Hava kaçak: Fiix kullanıcıları okunamadı");
            return null;
        }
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

    // ---------------- Fotoğraf dosyaları ----------------

    private List<FiixUploadFile> FotolariOku(int id)
    {
        var klasor = FotoKlasoru(id);
        if (!Directory.Exists(klasor)) return new();
        return Directory.GetFiles(klasor)
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select((f, i) => new FiixUploadFile(
                $"HavaKacagi-{id}-{i + 1}{Path.GetExtension(f)}",
                IcerikTuru(Path.GetExtension(f)),
                File.ReadAllBytes(f)))
            .ToList();
    }

    private void FotolariSil(int id)
    {
        try
        {
            var klasor = FotoKlasoru(id);
            if (Directory.Exists(klasor)) Directory.Delete(klasor, recursive: true);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Hava kaçak #{Id}: geçici fotoğraflar silinemedi", id);
        }
    }

    public static string Uzanti(string icerikTuru) => icerikTuru switch
    {
        "image/png" => ".png",
        "image/webp" => ".webp",
        "image/heic" => ".heic",
        "image/heif" => ".heif",
        _ => ".jpg"
    };

    private static string IcerikTuru(string uzanti) => uzanti.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".heic" => "image/heic",
        ".heif" => "image/heif",
        _ => "image/jpeg"
    };

    /// <summary>Dosyanın ilk baytlarından resim türünü bulur (uzantıya/tarayıcıya güvenmez). Resim değilse null.</summary>
    public static string? ResimTuru(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        if (b.Length >= 12 && b[4..8].SequenceEqual("ftyp"u8))
        {
            var marka = Encoding.ASCII.GetString(b[8..12]);
            if (marka is "heic" or "heix" or "hevc" or "heim" or "heis" or "mif1" or "msf1") return "image/heic";
        }
        return null;
    }

    // =====================================================================
    // Liste / özet / tekrar deneme
    // =====================================================================

    public async Task<List<HavaKacakBildirimi>> ListeAsync(int gun, HavaKacakDurumu? durum, string? arama, int enFazla = 500)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var baslangic = DateTime.UtcNow.AddDays(-gun);
        var q = db.HavaKacakBildirimleri.AsNoTracking().Where(b => b.Zaman >= baslangic);
        if (durum is not null) q = q.Where(b => b.Durum == durum);
        var liste = await q.OrderByDescending(b => b.Zaman).Take(enFazla).ToListAsync();
        if (string.IsNullOrWhiteSpace(arama)) return liste;

        var n = TurkceMetin.Normallestir(arama);
        return liste.Where(b => TurkceMetin.Normallestir(
                $"{b.VarlikYolu} {KisimAdlari.YoluCevir(b.VarlikYolu)} {b.VarlikKodu} {b.BildirenAdi} {b.Aciklama} {b.FiixIsEmriKodu} {b.Id}").Contains(n))
            .ToList();
    }

    public async Task<HavaKacakOzeti> OzetAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var bugun = DateTime.Today.ToUniversalTime();
        var otuz = DateTime.UtcNow.AddDays(-30);
        return new HavaKacakOzeti(
            await db.HavaKacakBildirimleri.CountAsync(b => b.Zaman >= bugun),
            await db.HavaKacakBildirimleri.CountAsync(b => b.Zaman >= otuz),
            await db.HavaKacakBildirimleri.CountAsync(b => b.Durum != HavaKacakDurumu.Gonderildi),
            await db.HavaKacakBildirimleri.CountAsync(b => b.Zaman >= otuz && b.Siddet == KacakSiddeti.Buyuk));
    }

    /// <summary>Formda "bu ekipman için son günlerde bildirim var" uyarısı için.</summary>
    public async Task<int> SonBildirimSayisiAsync(long varlikId, int gun = 7)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var baslangic = DateTime.UtcNow.AddDays(-gun);
        return await db.HavaKacakBildirimleri.CountAsync(b => b.VarlikId == varlikId && b.Zaman >= baslangic);
    }

    /// <summary>Tamamlanmamış kayıtları artan bekleme süresiyle (10 dk × deneme) tekrar gönderir.</summary>
    public async Task<int> BekleyenleriGonderAsync(CancellationToken ct)
    {
        List<(int Id, int Deneme, DateTime? Son)> adaylar;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            adaylar = (await db.HavaKacakBildirimleri.AsNoTracking()
                    .Where(b => b.Durum != HavaKacakDurumu.Gonderildi && b.DenemeSayisi < EnFazlaDeneme)
                    .OrderBy(b => b.Id)
                    .Select(b => new { b.Id, b.DenemeSayisi, b.SonDenemeZamani })
                    .Take(50)
                    .ToListAsync(ct))
                .Select(x => (x.Id, x.DenemeSayisi, x.SonDenemeZamani))
                .ToList();
        }

        var sayi = 0;
        foreach (var (id, deneme, son) in adaylar)
        {
            if (son is { } s && DateTime.UtcNow - s < TimeSpan.FromMinutes(10 * Math.Max(1, deneme))) continue;
            await GonderAsync(id, ct);
            sayi++;
        }
        return sayi;
    }

    /// <summary>Elle "Tekrar gönder" (deneme sayacını sıfırlar).</summary>
    public async Task<HavaKacakBildirimi?> TekrarGonderAsync(int id, string? kullanici)
    {
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var b = await db.HavaKacakBildirimleri.FirstOrDefaultAsync(x => x.Id == id);
            if (b is null) return null;
            b.DenemeSayisi = 1; // >1 olunca önce Fiix'te açılmış iş emri aranır
            await db.SaveChangesAsync();
        }
        logger.LogInformation("Hava kaçak #{Id}: {Kullanici} tekrar gönderiyor", id, kullanici);
        return await GonderAsync(id);
    }

    // ---------------- yardımcılar ----------------

    private static string Aciklama(Exception ex) => ex switch
    {
        FiixApiException f => f.Code is null ? f.Message : $"{f.Message} (kod: {f.Code})",
        TaskCanceledException => "zaman aşımı (Fiix yanıt vermedi)",
        HttpRequestException h => $"ağ hatası: {h.Message}",
        JsonException => "Fiix yanıtı çözümlenemedi",
        _ => ex.Message
    };

    private static string? Kisalt(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

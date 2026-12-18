using System.Globalization;
using System.Text.Json;
using BakimHub.Web.Data;
using BakimHub.Web.Services.Fiix;
using BakimHub.Web.Services.HavaKacak;
using BYTakip.Core.Metinler;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BakimHub.Web.Services.FiveWhy;

public sealed record AnalizTaramaBilgisi(DateTime? SonBasarili, DateTime? SonDeneme, bool SonBasariliMi, string? Mesaj,
    bool? OfflineKaydiVar, string? WoAlanlari, string? OfflineAlanlari);

/// <summary>
/// 5 Why Analiz modülü: Fiix'te 1 saati geçen duruşları bulur, her biri için 5 Neden analizi açar ve otomatik doldurur;
/// analizlerin listelenmesi, kaydedilmesi ve tamamlanması. Fiix'e yalnız tamamlanan analizin neden / aksiyon kodu ve
/// kısa açıklamaları, Fiix'te boş olan alanlara yazılır (FiixAnalizYazici, ayar: FiixeYaz).
/// </summary>
public sealed class FiveWhyServisi(
    IDbContextFactory<FiveWhyDbContext> dbf,
    FiixService fiix,
    HavaKacakVarlikServisi varliklar,
    CopilotAjanIstemcisi copilot,
    FiixKodServisi kodServisi,
    FiixAnalizYazici fiixYazici,
    IOptionsMonitor<FiveWhyAyarlari> ayarlar,
    ILogger<FiveWhyServisi> logger)
{
    public const string ModulAdresi = "/5-why-analiz";

    private readonly SemaphoreSlim _taramaKilidi = new(1, 1);

    /// <summary>Kayıtlar değiştiğinde (tarama, kaydetme) açık ekranları yenilemek için.</summary>
    public event Action? Degisti;

    public FiveWhyAyarlari Ayar => ayarlar.CurrentValue;

    // =====================================================================
    // Okuma / yazma
    // =====================================================================

    /// <summary>Kullanıcının görebildiği analizler (kapsam: tipindeki kısımlar; yöneticiler hepsini görür).</summary>
    public async Task<List<FiveWhyAnalizi>> ListeAsync(AnalizKapsami kapsam, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var liste = await db.Analizler.AsNoTracking()
            .OrderByDescending(a => a.DurusBaslangic)
            .Take(3000)
            .ToListAsync(ct);
        return liste.Where(a => kapsam.Gorur(a.KisimAdi, a.Disiplin)).ToList();
    }

    public async Task<int> BekleyenSayisiAsync(AnalizKapsami kapsam, CancellationToken ct = default)
    {
        if (kapsam.Bos) return 0;
        await using var db = await dbf.CreateDbContextAsync(ct);
        var acik = await db.Analizler.AsNoTracking()
            .Where(a => a.Durum == AnalizDurumu.Bekliyor || a.Durum == AnalizDurumu.Taslak)
            .Select(a => new { a.KisimAdi, a.Disiplin })
            .ToListAsync(ct);
        return acik.Count(a => kapsam.Gorur(a.KisimAdi, a.Disiplin));
    }

    public async Task<FiveWhyAnalizi?> GetirAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        return await db.Analizler.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
    }

    /// <summary>Benzer tamamlanmış analizler ve güncel otomatik öneri.</summary>
    public async Task<AnalizOnerisi> OneriAsync(FiveWhyAnalizi a, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var gecmis = await db.Analizler.AsNoTracking().Where(x => x.Durum == AnalizDurumu.Tamamlandi).ToListAsync(ct);
        return FiveWhyOnerici.Oner(a, gecmis);
    }

    /// <summary>Copilot Studio ajanı ayarlıysa "Copilot ile öner" kullanılabilir.</summary>
    public bool CopilotHazir => copilot.Hazir;
    public string CopilotAdi => copilot.Ayar.AjanAdi;

    /// <summary>
    /// Analizde seçilebilecek kodlar: appsettings listeleri + Fiix iş emirlerinde görülen kodlar + daha önce
    /// analizlerde kullanılan kodlar (tekrarsız, alfabetik).
    /// </summary>
    public async Task<KodListeleri> KodListeleriAsync(CancellationToken ct = default)
    {
        var ay = Ayar;
        await using var db = await dbf.CreateDbContextAsync(ct);
        var satirlar = await db.Analizler.AsNoTracking()
            .Select(x => new { x.FiixProblemKodu, x.FiixNedenKodu, x.FiixAksiyonKodu, x.ProblemKodu, x.NedenKodu, x.AksiyonKodu })
            .ToListAsync(ct);

        // Tanımlı listeler ("KOD - Açıklama") önce; iş emirlerinde görülen bir değer listede (kodu ya da açıklamasıyla) yoksa eklenir
        static List<string> Topla(IEnumerable<string?> tanimli, IEnumerable<string?> gorulen)
        {
            var liste = tanimli.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var g in gorulen.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                if (KodMetni.Bul(g, liste) is null) liste.Add(g);
            return liste.Order(StringComparer.Create(new CultureInfo("tr-TR"), true)).ToList();
        }

        var fiixKodlari = kodServisi.Onbellek;
        return new KodListeleri(
            Topla(ay.ProblemKodlari.Concat(fiixKodlari?.Problem ?? new()), satirlar.SelectMany(x => new[] { x.FiixProblemKodu, x.ProblemKodu })),
            Topla(ay.NedenKodlari.Concat(fiixKodlari?.Neden ?? new()), satirlar.SelectMany(x => new[] { x.FiixNedenKodu, x.NedenKodu })),
            Topla(ay.AksiyonKodlari.Concat(fiixKodlari?.Aksiyon ?? new()), satirlar.SelectMany(x => new[] { x.FiixAksiyonKodu, x.AksiyonKodu })));
    }

    /// <summary>Fiix'teki problem / neden / aksiyon kod listelerini şimdi yeniden okur (Yönetici).</summary>
    public async Task<string> FiixKodlariniYenileAsync(CancellationToken ct = default)
    {
        var mesaj = await kodServisi.YenileAsync(ct);
        Degisti?.Invoke();
        return mesaj;
    }

    /// <summary>Son okunan Fiix kod listelerinin özeti (ekranın altında gösterilir).</summary>
    public string? FiixKodBilgisi => kodServisi.Onbellek is { } k ? $"{k.Mesaj} ({k.Zaman:dd.MM.yyyy HH:mm})" : null;

    /// <summary>
    /// Ekibin girdiği 5 Neden'i (ve Fiix bilgilerini, kod listelerini, benzer analizleri) Copilot Studio ajanına gönderir;
    /// ajan kök nedeni, kategoriyi, kodları ve önleyici faaliyeti önerir. Öneri forma kendiliğinden yazılmaz.
    /// </summary>
    public async Task<(KokNedenOnerisi? Oneri, string Mesaj)> CopilotOneriAsync(FiveWhyAnalizi a, CancellationToken ct = default)
    {
        if (!copilot.Hazir) return (null, "Copilot ajanı ayarlanmamış.");
        var nedenSayisi = a.Nedenler().Count(n => !string.IsNullOrWhiteSpace(n));
        if (nedenSayisi < 2) return (null, "Önce en az 2 neden girin; ajan ekibin girdiği zinciri değerlendirir.");

        List<BenzerAnaliz> benzerler;
        await using (var db = await dbf.CreateDbContextAsync(ct))
        {
            var gecmis = await db.Analizler.AsNoTracking().Where(x => x.Durum == AnalizDurumu.Tamamlandi).ToListAsync(ct);
            benzerler = FiveWhyOnerici.Benzerler(a, gecmis);
        }
        var kodlar = await KodListeleriAsync(ct);
        var yanit = await copilot.SorAsync(CopilotAnalizIstemi.Olustur(a, benzerler, kodlar), ct);
        if (!yanit.Basarili) return (null, yanit.Metin);
        var oneri = CopilotAnalizIstemi.Cozumle(yanit.Metin, copilot.Ayar.AjanAdi, kodlar);
        if (oneri is null)
        {
            var ozet = yanit.Metin.Length > 300 ? yanit.Metin[..300] + "…" : yanit.Metin;
            return (null, "Ajan beklenen JSON'u döndürmedi. Ajanın talimatını kontrol edin. Yanıt: " + ozet);
        }
        return (oneri, $"{copilot.Ayar.AjanAdi} {yanit.Sure.TotalSeconds:0} saniyede yanıt verdi.");
    }

    /// <summary>Yönetici için bağlantı testi: ajana kısa bir mesaj gönderir.</summary>
    public Task<AjanYaniti> CopilotTestAsync(CancellationToken ct = default) =>
        copilot.SorAsync("Bakım Hub bağlantı testi. Yalnızca TAMAM yaz.", ct);

    /// <summary>
    /// Formdaki analiz alanlarını kaydeder. <paramref name="tamamla"/> ise analiz tamamlanır
    /// (en az EnAzNedenSayisi neden, kök neden ve çözüm / önleyici zorunlu). Fiix'ten gelen alanlara dokunulmaz.
    /// </summary>
    public async Task KaydetAsync(FiveWhyAnalizi form, string kullaniciAdi, bool tamamla, CancellationToken ct = default)
    {
        if (tamamla)
        {
            var enAz = Math.Clamp(Ayar.EnAzNedenSayisi, 1, 5);
            if (form.Nedenler().Count(n => !string.IsNullOrWhiteSpace(n)) < enAz)
                throw new InvalidOperationException($"En az {enAz} \"Neden\" girin.");
            if (string.IsNullOrWhiteSpace(form.KokNeden))
                throw new InvalidOperationException("Kök nedeni girin.");
            if (string.IsNullOrWhiteSpace(form.Cozum) && string.IsNullOrWhiteSpace(form.OnleyiciFaaliyet))
                throw new InvalidOperationException("Çözüm ya da önleyici faaliyeti girin.");
        }

        await using var db = await dbf.CreateDbContextAsync(ct);
        var a = await db.Analizler.FirstOrDefaultAsync(x => x.Id == form.Id, ct)
                ?? throw new InvalidOperationException("Analiz bulunamadı.");

        a.ProblemTanimi = Bos(form.ProblemTanimi, 500);
        a.Neden1 = Bos(form.Neden1, 500);
        a.Neden2 = Bos(form.Neden2, 500);
        a.Neden3 = Bos(form.Neden3, 500);
        a.Neden4 = Bos(form.Neden4, 500);
        a.Neden5 = Bos(form.Neden5, 500);
        a.KokNeden = Bos(form.KokNeden, 500);
        a.KokNedenKategorisi = Bos(form.KokNedenKategorisi, 50);
        a.ProblemKodu = Bos(form.ProblemKodu, 300);
        a.NedenKodu = Bos(form.NedenKodu, 300);
        a.AksiyonKodu = Bos(form.AksiyonKodu, 300);
        a.NedenAciklamasi = Bos(form.NedenAciklamasi, 500);
        a.OneriKaynagi = Bos(form.OneriKaynagi, 500);
        a.Cozum = Bos(form.Cozum, 1000);
        a.OnleyiciFaaliyet = Bos(form.OnleyiciFaaliyet, 1000);
        a.Sorumlu = Bos(form.Sorumlu, 150);
        a.Termin = form.Termin?.Date;
        a.Not = Bos(form.Not, 1000);
        a.GuncellemeZamani = DateTime.Now;
        a.GuncelleyenAdi = kullaniciAdi;

        if (tamamla)
        {
            a.Durum = AnalizDurumu.Tamamlandi;
            a.TamamlayanAdi = kullaniciAdi;
            a.TamamlanmaZamani = DateTime.Now;
        }
        else if (a.Durum == AnalizDurumu.Bekliyor)
        {
            a.Durum = AnalizDurumu.Taslak;
        }

        await db.SaveChangesAsync(ct);
        Degisti?.Invoke();
    }

    /// <summary>
    /// Tamamlanmış analizin neden açıklaması / neden kodu / aksiyon kodu / çözümünü Fiix iş emrine yazar
    /// (Fiix'te dolu alanlara dokunmaz) ve sonucu analize kaydeder.
    /// </summary>
    public async Task<FiixYazimSonucu> FiixeYazAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var a = await db.Analizler.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new InvalidOperationException("Analiz bulunamadı.");
        if (a.Durum != AnalizDurumu.Tamamlandi)
            return new(false, false, "Yalnız tamamlanmış analizler Fiix'e yazılır.");

        var sonuc = await fiixYazici.YazAsync(a, ct);
        a.FiixYazimMesaji = Kisalt(sonuc.Mesaj, 1000);
        if (sonuc.Basarili) a.FiixYazimZamani = DateTime.Now;
        await db.SaveChangesAsync(ct);
        Degisti?.Invoke();
        return sonuc;
    }

    /// <summary>"Analiz gerekmez" (ör. planlı duruş) ya da tamamlanmış analizi yeniden açma.</summary>
    public async Task DurumAyarlaAsync(int id, AnalizDurumu durum, string kullaniciAdi, string? not, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var a = await db.Analizler.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new InvalidOperationException("Analiz bulunamadı.");
        a.Durum = durum;
        if (!string.IsNullOrWhiteSpace(not)) a.Not = Bos(not, 1000);
        if (durum != AnalizDurumu.Tamamlandi)
        {
            a.TamamlayanAdi = null;
            a.TamamlanmaZamani = null;
        }
        a.GuncellemeZamani = DateTime.Now;
        a.GuncelleyenAdi = kullaniciAdi;
        await db.SaveChangesAsync(ct);
        Degisti?.Invoke();
    }

    public async Task<AnalizTaramaBilgisi> TaramaBilgisiAsync(CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var d = await db.TaramaDurumu.AsNoTracking().FirstOrDefaultAsync(ct);
        return d is null
            ? new AnalizTaramaBilgisi(null, null, false, null, null, null, null)
            : new AnalizTaramaBilgisi(d.SonBasariliTarama, d.SonDeneme, d.SonBasarili, d.SonMesaj,
                d.OfflineKaydiVar, d.WoAlanlari?.Replace(WoAlanSurumu, ""), d.OfflineAlanlari);
    }

    // =====================================================================
    // Fiix taraması
    // =====================================================================

    private sealed class Aday
    {
        public required string Anahtar { get; init; }
        public long? WoId { get; init; }
        public long? AssetId { get; set; }
        public DateTime Baslangic { get; set; }
        public DateTime? Bitis { get; set; }
        public double Dakika { get; set; }
        public required string SureKaynagi { get; init; }
        public string? DurusNedeni { get; set; }
    }

    private static readonly string[] WoZorunlu = { "id", "strCode", "strDescription" };
    /// <summary>Okunacak alan listesi değişince saklanan "desteklenen alanlar" yeniden bulunur.</summary>
    private const string WoAlanSurumu = "v2|";
    private static readonly string[] WoBilinenAlanlar =
    {
        "dtmDateCreated", "dtmDateCompleted", "strCompletionNotes", "dv_intMaintenanceTypeID",
        // Arıza kodları (Fiix'te "RCA" adıyla): Sorun / Neden / Aksiyon kodu
        "intRCAProblemID", "intRCACauseID", "intRCAActionID",
        "dv_intRCAProblemID", "dv_intRCACauseID", "dv_intRCAActionID",
        // Tamamlama sekmesindeki kısa "Neden" / "Çözüm" metinleri (adları doğrulanmadı; bulunanlar kullanılır)
        "strRCACause", "strRCAAction", "strRootCause", "strCause", "strCauseDescription",
        "strSolution", "strResolution", "strActionDescription", "strAdminNotes"
    };

    /// <summary>
    /// Son taramadan bu yana (ilk seferde <see cref="FiveWhyAyarlari.IlkTaramaGun"/> gün) biten ve
    /// <see cref="FiveWhyAyarlari.EnAzDurusDakika"/> dakikayı geçen duruşlar için analiz açar.
    /// Açık (Bekliyor) analizlerin Fiix bilgilerini tazeler; tamamlanmışlara dokunmaz. Sonuç mesajını döner.
    /// </summary>
    public async Task<string> TaraAsync(CancellationToken ct = default)
    {
        await _taramaKilidi.WaitAsync(ct);
        try
        {
            var ay = Ayar;
            await using var db = await dbf.CreateDbContextAsync(ct);
            var durum = await db.TaramaDurumu.FirstOrDefaultAsync(ct);
            if (durum is null)
            {
                durum = new AnalizTaramaDurumu();
                db.TaramaDurumu.Add(durum);
            }
            durum.SonDeneme = DateTime.Now;

            try
            {
                var mesaj = await TaraIcAsync(db, durum, ay, ct);
                durum.SonBasarili = true;
                durum.SonMesaj = Kisalt(mesaj, 2000);
                await db.SaveChangesAsync(ct);
                Degisti?.Invoke();
                return mesaj;
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException
                                       || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                durum.SonBasarili = false;
                durum.SonMesaj = Kisalt("Fiix taranamadı: " + ex.Message, 2000);
                await db.SaveChangesAsync(CancellationToken.None);
                logger.LogWarning(ex, "5 Why taraması başarısız");
                return durum.SonMesaj;
            }
        }
        finally { _taramaKilidi.Release(); }
    }

    private async Task<string> TaraIcAsync(FiveWhyDbContext db, AnalizTaramaDurumu durum, FiveWhyAyarlari ay,
        CancellationToken ct)
    {
        var s = await fiix.GetSettingsAsync();
        if (s is null || string.IsNullOrEmpty(s.ProtectedSecret))
            throw new FiixApiException("Fiix bağlantısı tanımlı değil (Yönetim → Fiix bağlantısı).");
        if (!s.IsEnabled)
            throw new FiixApiException("Fiix entegrasyonu kapalı (Yönetim → Fiix bağlantısı).");

        var taramaBasi = DateTime.Now;
        var since = durum.SonBasariliTarama?.AddHours(-6) ?? taramaBasi.AddDays(-Math.Max(1, ay.IlkTaramaGun));
        var enAz = Math.Max(1, ay.EnAzDurusDakika);
        var kaynak = (ay.SureKaynagi ?? "Otomatik").Trim().ToLowerInvariant();
        var notlar = new List<string>();
        var adaylar = new Dictionary<string, Aday>();

        // ---- 1) Ekipman devre dışı (offline → online) kayıtları ----
        if (kaynak != "isemri")
        {
            try
            {
                // Başlangıca göre süz (bitiş alanı boş olabildiği için); uzun duruşlar için 14 gün pay
                var filtre = new object[] { new { ql = "dtmOfflineFrom >= ?", parameters = new object[] { FiixJson.ToFiltreTarihi(since.AddDays(-14)) } } };
                var (kayitlar, destek, _) = await fiix.FindAllWithFallbackAsync(s, "AssetOfflineTracker",
                    new[] { "id", "intAssetID", "dtmOfflineFrom" },
                    new[] { "intWorkOrderID", "dv_intReasonOfflineID", "strOfflineAdditionalInfo" }.Concat(OfflineBitisAlanlari).ToArray(),
                    filtre, maxTotal: 5000, ct: ct);
                durum.OfflineKaydiVar = true;
                durum.OfflineAlanlari = Kisalt(string.Join(", ", destek), 2000);

                // Bitiş alanı boşsa: bağlı iş emrinin tamamlanma zamanı
                var bitisYokWo = kayitlar
                    .Where(k => OfflineBitisi(k) is null && FiixJson.Long(k, "intWorkOrderID") is not null)
                    .Select(k => FiixJson.Long(k, "intWorkOrderID")!.Value).Distinct().ToList();
                var woBitisleri = await IsEmriTamamlanmalariAsync(s, bitisYokWo, ct);

                int tarihYok = 0, kisa = 0, devam = 0, woBitisi = 0;
                string? ornek = null;
                foreach (var k in kayitlar)
                {
                    var bas = FiixJson.Date(k, "dtmOfflineFrom");
                    var bit = OfflineBitisi(k);
                    var bitisKaynagi = "Offline kaydı";
                    if (bit is null && FiixJson.Long(k, "intWorkOrderID") is long bagliWo)
                    {
                        if (woBitisleri.TryGetValue(bagliWo, out var tamam)) { bit = tamam; bitisKaynagi = "Offline başlangıcı → iş emri tamamlanması"; woBitisi++; }
                        else { devam++; continue; }   // iş emri henüz tamamlanmadı: duruş sürüyor
                    }
                    if (bas is null || bit is null || bit <= bas)
                    {
                        tarihYok++;
                        ornek ??= Kisalt(k.GetRawText(), 500);
                        continue;
                    }
                    var dk = (bit.Value - bas.Value).TotalMinutes;
                    if (dk < enAz)
                    {
                        kisa++;
                        continue;
                    }

                    var woId = FiixJson.Long(k, "intWorkOrderID");
                    var anahtar = woId is long w ? $"wo:{w}" : $"ot:{FiixJson.Long(k, "id")}";
                    var neden = string.Join(" · ", new[] { FiixJson.Str(k, "dv_intReasonOfflineID"), FiixJson.Str(k, "strOfflineAdditionalInfo") }
                        .Where(x => !string.IsNullOrWhiteSpace(x)));
                    if (adaylar.TryGetValue(anahtar, out var onceki))
                    {
                        // Aynı iş emrine bağlı birden fazla duruş: süreler toplanır
                        onceki.Dakika += dk;
                        if (bas < onceki.Baslangic) onceki.Baslangic = bas.Value;
                        if (onceki.Bitis is null || bit > onceki.Bitis) onceki.Bitis = bit;
                    }
                    else
                    {
                        adaylar[anahtar] = new Aday
                        {
                            Anahtar = anahtar, WoId = woId, AssetId = FiixJson.Long(k, "intAssetID"),
                            Baslangic = bas.Value, Bitis = bit, Dakika = dk, SureKaynagi = bitisKaynagi,
                            DurusNedeni = neden.Length == 0 ? null : neden
                        };
                    }
                }
                notlar.Add($"{kayitlar.Count} offline kaydı okundu; {adaylar.Count} duruş {enAz} dk'yı geçiyor.");
                if (woBitisi > 0) notlar.Add($"{woBitisi} kaydın bitişi bağlı iş emrinin tamamlanmasından alındı.");
                if (devam > 0) notlar.Add($"{devam} duruş sürüyor (iş emri tamamlanmadı).");
                if (kisa > 0) notlar.Add($"{kisa} kayıt {enAz} dk'dan kısa.");
                if (tarihYok > 0) notlar.Add($"{tarihYok} kaydın tarihi okunamadı (örnek kayıt: {ornek}).");
            }
            catch (FiixApiException ex)
            {
                durum.OfflineKaydiVar = false;
                notlar.Add("Offline kayıtları okunamadı: " + ex.Message);
                if (kaynak == "offline") throw;
            }
        }

        // ---- 2) Gerekirse: arıza iş emrinin açılış → tamamlanma süresi ----
        // "Otomatik": offline kaydı olmayan arıza iş emirleri de açılış → tamamlanma süresiyle eklenir
        // (teknisyenler makineyi Fiix'te her zaman çevrimdışı işaretlemiyor).
        if (kaynak != "offline")
        {
            var tipIdleri = await BakimTipiIdleriAsync(s, ay.ArizaBakimTipleri, ct);
            var kosullar = new List<string> { "dtmDateCompleted >= ?" };
            var parametreler = new List<object> { FiixJson.ToFiltreTarihi(since) };
            if (tipIdleri.Count > 0)
            {
                kosullar.Add($"intMaintenanceTypeID IN ({string.Join(",", tipIdleri.Select(_ => "?"))})");
                parametreler.AddRange(tipIdleri.Select(t => (object)t));
            }
            var filtre = new object[] { new { ql = string.Join(" AND ", kosullar), parameters = parametreler.ToArray() } };
            var wolar = await fiix.FindAllAsync(s, "WorkOrder", "id, dtmDateCreated, dtmDateCompleted", filtre, maxTotal: 5000, ct: ct);
            int sayi = 0, uzun = 0;
            foreach (var w in wolar)
            {
                var bas = FiixJson.Date(w, "dtmDateCreated");
                var bit = FiixJson.Date(w, "dtmDateCompleted");
                if (bas is null || bit is null || bit <= bas || FiixJson.Long(w, "id") is not long id) continue;
                var dk = (bit.Value - bas.Value).TotalMinutes;
                if (dk < enAz) continue;
                if (dk > Math.Max(1, ay.IsEmriSuresiEnFazlaSaat) * 60) { uzun++; continue; }   // iş emri açık kalmış; duruş değil
                var anahtar = $"wo:{id}";
                if (adaylar.ContainsKey(anahtar)) continue;
                adaylar[anahtar] = new Aday
                {
                    Anahtar = anahtar, WoId = id, Baslangic = bas.Value, Bitis = bit, Dakika = dk, SureKaynagi = "İş emri süresi"
                };
                sayi++;
            }
            notlar.Add($"{wolar.Count} tamamlanan arıza iş emri okundu; {sayi} tanesi {enAz} dk'yı geçiyor.");
            if (uzun > 0) notlar.Add($"{uzun} iş emri {ay.IsEmriSuresiEnFazlaSaat} saatten uzun açık kaldığı için duruş sayılmadı.");
        }

        if (adaylar.Count == 0)
        {
            durum.SonBasariliTarama = taramaBasi;
            return string.Join(" ", notlar.Append("Yeni analiz yok."));
        }

        // ---- 3) İş emri ayrıntıları ve ekipmanlar ----
        var woIdleri = adaylar.Values.Where(a => a.WoId is not null).Select(a => a.WoId!.Value).Distinct().ToList();
        var isEmirleri = await IsEmirleriAsync(s, durum, woIdleri, ay, ct);
        var varliksiz = adaylar.Values.Where(a => a.AssetId is null && a.WoId is not null).Select(a => a.WoId!.Value).Distinct().ToList();
        var woVarliklari = await IsEmriVarliklariAsync(s, varliksiz, ct);
        foreach (var a in adaylar.Values.Where(a => a.AssetId is null && a.WoId is not null))
            if (woVarliklari.TryGetValue(a.WoId!.Value, out var v)) a.AssetId = v;

        var agac = await varliklar.AgacAsync(ct);

        // ---- 4) Kaydet ----
        // Eşik yükseltildiyse: kimsenin çalışmadığı (Bekliyor) kısa duruş analizlerini kaldır
        var yeniHesaplanan = adaylar.Keys.ToList();
        var kisalar = await db.Analizler
            .Where(x => x.Durum == AnalizDurumu.Bekliyor && x.DurusDakika < enAz && !yeniHesaplanan.Contains(x.KaynakAnahtari))
            .ToListAsync(ct);
        if (kisalar.Count > 0)
        {
            db.Analizler.RemoveRange(kisalar);
            notlar.Add($"{kisalar.Count} bekleyen kısa duruş analizi ({enAz} dk altı) kaldırıldı.");
        }
        var anahtarlar = adaylar.Keys.ToList();
        var mevcut = await db.Analizler.Where(x => anahtarlar.Contains(x.KaynakAnahtari)).ToDictionaryAsync(x => x.KaynakAnahtari, ct);
        var gecmis = await db.Analizler.AsNoTracking().Where(x => x.Durum == AnalizDurumu.Tamamlandi).ToListAsync(ct);
        int yeni = 0, guncel = 0, haric = 0;
        foreach (var aday in adaylar.Values)
        {
            mevcut.TryGetValue(aday.Anahtar, out var a);
            if (a is not null && !a.Acik) continue; // tamamlanmış ya da "gerek yok": dokunma
            var yeniMi = a is null;
            a ??= new FiveWhyAnalizi { KaynakAnahtari = aday.Anahtar, OlusturmaZamani = DateTime.Now };

            a.SureKaynagi = aday.SureKaynagi;
            a.DurusBaslangic = aday.Baslangic;
            a.DurusBitis = aday.Bitis;
            a.DurusDakika = (int)Math.Round(aday.Dakika);
            a.FiixDurusNedeni = Kisalt(aday.DurusNedeni, 1000);
            a.FiixIsEmriId = aday.WoId;

            if (aday.WoId is long wid && isEmirleri.TryGetValue(wid, out var wo))
                IsEmriAlanlariniYaz(a, wo, ay);
            if (HaricTip(a.BakimTipi, ay))
            {
                // Planlı bakım gibi arıza olmayan duruş: yeni analiz açma, dokunulmamış olanı kaldır
                if (!yeniMi && a.Durum == AnalizDurumu.Bekliyor) { db.Analizler.Remove(a); haric++; }
                else if (yeniMi) haric++;
                continue;
            }
            if (aday.AssetId is long aid)
                YeriYaz(a, aid, agac);
            a.Disiplin = DisiplinBul(a.BakimTipi, ay);

            // Kullanıcı henüz çalışmadıysa (Bekliyor) boş alanları otomatik doldur
            if (a.Durum == AnalizDurumu.Bekliyor)
                FiveWhyOnerici.BoslariDoldur(a, FiveWhyOnerici.Oner(a, gecmis));

            if (yeniMi) { db.Analizler.Add(a); yeni++; }
            else guncel++;
        }
        await db.SaveChangesAsync(ct);
        durum.SonBasariliTarama = taramaBasi;
        notlar.Add($"{yeni} yeni analiz açıldı, {guncel} açık analiz güncellendi.");
        if (haric > 0) notlar.Add($"{haric} duruş arıza dışı bakım tipinde olduğu için alınmadı ({string.Join(", ", ay.HaricBakimTipleri)}).");

        // Fiix arıza kodu listeleri: günde bir
        try
        {
            if (await kodServisi.GerekirseYenileAsync(ct) is { } kodNotu) notlar.Add(kodNotu);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Fiix kod listeleri okunamadı");
            notlar.Add("Fiix kod listeleri okunamadı: " + ex.Message);
        }
        logger.LogInformation("5 Why taraması: {Ozet}", string.Join(" ", notlar));
        return string.Join(" ", notlar);
    }

    private static bool HaricTip(string? bakimTipi, FiveWhyAyarlari ay)
    {
        if (string.IsNullOrWhiteSpace(bakimTipi)) return false;
        static string N(string x) => TurkceMetin.Normallestir(x).Trim().ToLowerInvariant();
        var n = N(bakimTipi);
        return ay.HaricBakimTipleri.Any(h => !string.IsNullOrWhiteSpace(h) && N(h) == n);
    }

    /// <summary>Çevrimdışı kaydının bitişi için denenen alan adları (kiracıda hangisi doluysa).</summary>
    private static readonly string[] OfflineBitisAlanlari = { "dtmOffLineTo", "dtmOfflineTo" };

    private static DateTime? OfflineBitisi(JsonElement k)
    {
        foreach (var alan in OfflineBitisAlanlari)
            if (FiixJson.Date(k, alan) is { } t) return t;
        return null;
    }

    /// <summary>Verilen iş emirlerinden tamamlanmış olanların tamamlanma zamanı.</summary>
    private async Task<Dictionary<long, DateTime>> IsEmriTamamlanmalariAsync(FiixConnection s, List<long> idler, CancellationToken ct)
    {
        var sonuc = new Dictionary<long, DateTime>();
        foreach (var parca in idler.Chunk(50))
        {
            var filtre = new object[] { new { ql = $"id IN ({string.Join(",", parca.Select(_ => "?"))})", parameters = parca.Cast<object>().ToArray() } };
            var wolar = await fiix.FindAllAsync(s, "WorkOrder", "id, dtmDateCompleted", filtre, ct: ct);
            foreach (var w in wolar)
                if (FiixJson.Long(w, "id") is long id && FiixJson.Date(w, "dtmDateCompleted") is { } t) sonuc[id] = t;
        }
        return sonuc;
    }

    private async Task<Dictionary<long, JsonElement>> IsEmirleriAsync(FiixConnection s, AnalizTaramaDurumu durum,
        List<long> idler, FiveWhyAyarlari ay, CancellationToken ct)
    {
        var sonuc = new Dictionary<long, JsonElement>();
        if (idler.Count == 0) return sonuc;

        var istege = WoBilinenAlanlar.Concat(ay.EkIsEmriAlanlari.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()))
            .Distinct().ToArray();
        foreach (var parca in idler.Chunk(50))
        {
            var filtre = new object[] { new { ql = $"id IN ({string.Join(",", parca.Select(_ => "?"))})", parameters = parca.Cast<object>().ToArray() } };
            List<JsonElement>? liste = null;
            if (durum.WoAlanlari?.StartsWith(WoAlanSurumu, StringComparison.Ordinal) == true)
            {
                try
                {
                    liste = await fiix.FindAllAsync(s, "WorkOrder", durum.WoAlanlari[WoAlanSurumu.Length..], filtre, ct: ct);
                }
                catch (FiixApiException)
                {
                    durum.WoAlanlari = null; // alanlar değişmiş: aşağıda yeniden bulunur
                }
            }
            if (liste is null)
            {
                // İlk sefer: bu kiracıda hangi alanların okunabildiğini bul ve sakla (sonraki taramalar tek çağrı)
                var (l, destek, _) = await fiix.FindAllWithFallbackAsync(s, "WorkOrder", WoZorunlu, istege, filtre, ct: ct);
                liste = l;
                durum.WoAlanlari = Kisalt(WoAlanSurumu + string.Join(", ", destek), 2000);
            }
            foreach (var w in liste)
                if (FiixJson.Long(w, "id") is long id) sonuc[id] = w;
        }
        return sonuc;
    }

    private async Task<Dictionary<long, long>> IsEmriVarliklariAsync(FiixConnection s, List<long> woIdleri, CancellationToken ct)
    {
        var sonuc = new Dictionary<long, long>();
        foreach (var parca in woIdleri.Chunk(50))
        {
            var filtre = new object[] { new { ql = $"intWorkOrderID IN ({string.Join(",", parca.Select(_ => "?"))})", parameters = parca.Cast<object>().ToArray() } };
            try
            {
                var liste = await fiix.FindAllAsync(s, "WorkOrderAsset", "id, intWorkOrderID, intAssetID", filtre, ct: ct);
                foreach (var x in liste)
                    if (FiixJson.Long(x, "intWorkOrderID") is long w && FiixJson.Long(x, "intAssetID") is long a)
                        sonuc.TryAdd(w, a);
            }
            catch (FiixApiException ex)
            {
                logger.LogWarning(ex, "İş emri ekipmanları okunamadı");
            }
        }
        return sonuc;
    }

    private async Task<List<long>> BakimTipiIdleriAsync(FiixConnection s, string[] tanimlar, CancellationToken ct)
    {
        var istenen = tanimlar.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => TurkceMetin.Normallestir(x)).ToHashSet();
        if (istenen.Count == 0) return new();
        var tipler = await fiix.FindAllAsync(s, "MaintenanceType", "id, strName", ct: ct);
        return tipler
            .Where(t => istenen.Contains(TurkceMetin.Normallestir(FiixJson.Str(t, "strName")))
                        || istenen.Contains(FiixJson.Long(t, "id")?.ToString(CultureInfo.InvariantCulture) ?? "-"))
            .Select(t => FiixJson.Long(t, "id") ?? 0).Where(id => id > 0).ToList();
    }

    private static void IsEmriAlanlariniYaz(FiveWhyAnalizi a, JsonElement w, FiveWhyAyarlari ay)
    {
        a.IsEmriKodu = Kisalt(FiixJson.Str(w, "strCode"), 50);
        a.ArizaAciklamasi = Kisalt(FiixJson.Str(w, "strDescription"), 4000);
        a.BakimTipi = Kisalt(FiixJson.Str(w, "dv_intMaintenanceTypeID"), 150);
        a.FiixTamamlamaNotu = Kisalt(FiixJson.Str(w, "strCompletionNotes"), 4000);
        a.FiixProblemKodu = Kisalt(FiixJson.Str(w, "dv_intRCAProblemID"), 1000);
        a.FiixNedenKodu = Kisalt(FiixJson.Str(w, "dv_intRCACauseID"), 300);
        a.FiixAksiyonKodu = Kisalt(FiixJson.Str(w, "dv_intRCAActionID"), 300);

        var neden = Ilk(FiixJson.Str(w, "strRCACause"), FiixJson.Str(w, "strRootCause"), FiixJson.Str(w, "strCause"), FiixJson.Str(w, "strCauseDescription"));
        var cozum = Ilk(FiixJson.Str(w, "strRCAAction"), FiixJson.Str(w, "strSolution"), FiixJson.Str(w, "strResolution"), FiixJson.Str(w, "strActionDescription"));
        // Ayarda verilen ek alanlar: adında neden/cause geçen nedene, diğerleri çözüme
        foreach (var alan in ay.EkIsEmriAlanlari.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var deger = FiixJson.Str(w, alan.Trim());
            if (deger is null) continue;
            var n = TurkceMetin.Normallestir(alan);
            if (n.Contains("cause") || n.Contains("neden")) neden ??= deger;
            else cozum ??= deger;
        }
        a.FiixNeden = Kisalt(neden, 1000);
        a.FiixCozum = Kisalt(cozum, 1000);
    }

    private static void YeriYaz(FiveWhyAnalizi a, long varlikId, HavaKacakVarlikServisi.Agac agac)
    {
        a.VarlikId = varlikId;
        var d = agac.Bul(varlikId);
        a.VarlikAdi = Kisalt(d?.Ad, 300);
        a.VarlikKodu = Kisalt(d?.Kod, 100);
        if (d is null) return;
        var konum = agac.Konum(varlikId);
        a.KisimAdi = konum.Kisim?.Ad;
        var makine = konum.Makine ?? d;
        a.MakineAdi = Kisalt(makine.Ad, 300);
        a.MakineKodu = Kisalt(makine.Kod, 100);
    }

    /// <summary>Bakım tipine göre Mekanik / Elektronik / Genel (analiz ilgili yöneticilere düşer).</summary>
    public static string DisiplinBul(string? bakimTipi, FiveWhyAyarlari ay)
    {
        var n = TurkceMetin.Normallestir(bakimTipi);
        if (n.Length == 0) return "Genel";
        if (ay.MekanikAnahtarlari.Any(k => n.Contains(TurkceMetin.Normallestir(k)))) return "Mekanik";
        if (ay.ElektronikAnahtarlari.Any(k => n.Contains(TurkceMetin.Normallestir(k)))) return "Elektronik";
        return "Genel";
    }

    private static string? Ilk(params string?[] d) => d.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
    private static string? Bos(string? s, int n) => string.IsNullOrWhiteSpace(s) ? null : Kisalt(s.Trim(), n);
    private static string? Kisalt(string? s, int n) => s is null ? null : s.Length <= n ? s : s[..n];
}

/// <summary>Fiix'i belirli aralıklarla tarar (appsettings → FiveWhy:TaramaDakika).</summary>
public sealed class FiveWhyTarayici(FiveWhyServisi servis, ILogger<FiveWhyTarayici> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(45), ct); }
        catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            if (servis.Ayar.Aktif)
            {
                try { await servis.TaraAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex) { logger.LogError(ex, "5 Why taraması hata verdi"); }
            }
            try { await Task.Delay(TimeSpan.FromMinutes(Math.Max(10, servis.Ayar.TaramaDakika)), ct); }
            catch (OperationCanceledException) { break; }
        }
    }
}

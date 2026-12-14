using System.Globalization;
using BakimHub.Web.Data;
using BakimHub.Web.Services.Fiix;
using BYTakip.Infrastructure;
using BYTakip.Infrastructure.Veri;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services.ByTakip;

public enum FiixKapanisSecimi
{
    /// <summary>Fiix iş emrini seçilen kapanış durumuna al, tamamlama bilgilerini yaz.</summary>
    Kapat,
    /// <summary>Durumu değiştirmeden sadece tamamlama notunu yaz.</summary>
    SadeceNot,
    /// <summary>Fiix'e hiçbir şey yazma.</summary>
    Dokunma
}

public sealed record FiixKapatmaIstegi(
    int OlumsuzlukId,
    FiixKapanisSecimi Secim,
    long? HedefDurumId,
    string? Not,
    bool GorevleriTamamla,
    DateTime TamamlanmaZamani,
    string KullaniciId,
    string KullaniciAdi,
    string KullaniciGorunenAd);

public sealed record FiixKapatmaSonucu(int WoKodu, bool Basarili, string Mesaj);

/// <summary>
/// BY Takip'te kapatılan olumsuzluğun bağlı (açık) Fiix iş emirlerini Fiix'te kapatır ya da tamamlama notunu yazar,
/// ardından BY Takip'teki iş emri kaydını da günceller. Her işlem Hub denetim kaydına yazılır.
/// </summary>
public sealed class FiixIsEmriKapatici(
    FiixService fiix,
    FiixWorkOrderService isEmirleri,
    IDbContextFactory<AppDbContext> byDb,
    OlumsuzlukServisi olumsuzluklar,
    AuditService audit,
    ILogger<FiixIsEmriKapatici> logger)
{
    private List<FiixUser>? _kullanicilar;

    /// <summary>Fiix bağlantısı tanımlı ve açık mı?</summary>
    public async Task<bool> HazirMiAsync()
    {
        var s = await fiix.GetSettingsAsync();
        return s is { IsEnabled: true } && !string.IsNullOrEmpty(s.ProtectedSecret);
    }

    public Task<List<FiixStatus>> DurumlarAsync(CancellationToken ct = default) => isEmirleri.GetStatusesAsync(ct);

    /// <summary>Tamamlandı için "Closed/Complete/Kapalı/Tamamlandı", iptal için "Cancel/İptal" adlı durumu önerir.</summary>
    public static long? VarsayilanDurum(IEnumerable<FiixStatus> durumlar, bool iptal)
    {
        static string N(string s) => s.ToLower(new CultureInfo("tr-TR"));
        var liste = durumlar.ToList();
        if (iptal)
        {
            var c = liste.FirstOrDefault(d => N(d.Name).Contains("cancel") || N(d.Name).Contains("iptal"));
            if (c is not null) return c.Id;
        }
        return liste.FirstOrDefault(d => (N(d.Name).Contains("complete") || N(d.Name).Contains("closed")
                                         || N(d.Name).Contains("kapal") || N(d.Name).Contains("tamam"))
                                        && !N(d.Name).Contains("cancel") && !N(d.Name).Contains("iptal"))?.Id
               ?? liste.FirstOrDefault(d => N(d.Name).Contains("clos") || N(d.Name).Contains("kapa"))?.Id;
    }

    public async Task<List<FiixKapatmaSonucu>> UygulaAsync(FiixKapatmaIstegi istek, CancellationToken ct = default)
    {
        var sonuclar = new List<FiixKapatmaSonucu>();
        if (istek.Secim == FiixKapanisSecimi.Dokunma) return sonuclar;

        await using var db = await byDb.CreateDbContextAsync(ct);
        var olumsuzluk = await db.Olumsuzluklar.Include(o => o.IsEmirleri).FirstOrDefaultAsync(o => o.Id == istek.OlumsuzlukId, ct);
        if (olumsuzluk is null) return sonuclar;

        var hedefler = olumsuzluk.IsEmirleri.Where(w => w.WoKodu is not null && w.OpenWorkAcik).ToList();
        if (hedefler.Count == 0) return sonuclar;

        var ayar = await fiix.GetSettingsAsync()
                   ?? throw new FiixApiException("Fiix bağlantısı tanımlı değil.");

        // Hub kullanıcısını adından Fiix kullanıcısıyla eşleştir (bulunamazsa "tamamlayan" gönderilmez)
        long? tamamlayanId = null;
        if (istek.Secim == FiixKapanisSecimi.Kapat)
        {
            try
            {
                _kullanicilar ??= await isEmirleri.GetUsersAsync(ct);
                var tr = new CultureInfo("tr-TR");
                tamamlayanId = _kullanicilar.FirstOrDefault(u =>
                    string.Compare(u.Name, istek.KullaniciGorunenAd, tr, CompareOptions.IgnoreCase) == 0)?.Id;
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException)
            {
                logger.LogWarning(ex, "Fiix kullanıcıları okunamadı; tamamlayan gönderilmeyecek.");
            }
        }

        var damga = $"BY Olumsuzluk #{olumsuzluk.Id}";
        var imza = $"— Bakım Hub · {damga} ({olumsuzluk.Makina}) · {istek.KullaniciGorunenAd} · {DateTime.Now:dd.MM.yyyy HH:mm}";

        foreach (var w in hedefler)
        {
            var kod = w.WoKodu!.Value;
            try
            {
                var fwo = await isEmirleri.GetByCodeAsync(kod.ToString(CultureInfo.InvariantCulture), ct);
                if (fwo is null)
                {
                    sonuclar.Add(new FiixKapatmaSonucu(kod, false, "Fiix'te bulunamadı."));
                    continue;
                }

                // Not: mevcut tamamlama notu korunur, Hub notu altına eklenir (aynı olumsuzluk için tekrar eklenmez)
                var yeniNot = string.Join(Environment.NewLine,
                    new[] { istek.Not?.Trim(), imza }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var not = string.IsNullOrWhiteSpace(fwo.CompletionNotes) ? yeniNot
                        : fwo.CompletionNotes!.Contains(damga) ? fwo.CompletionNotes
                        : fwo.CompletionNotes + Environment.NewLine + yeniNot;

                long? durumId;
                DateTime? tamamlanma = null;
                if (istek.Secim == FiixKapanisSecimi.Kapat)
                {
                    durumId = istek.HedefDurumId
                              ?? throw new FiixApiException("Fiix kapanış durumu seçilmedi.");
                    tamamlanma = istek.TamamlanmaZamani;

                    if (istek.GorevleriTamamla)
                        await GorevleriTamamlaAsync(ayar, fwo.Id, tamamlayanId, tamamlanma.Value, istek.Not, ct);
                }
                else
                {
                    durumId = fwo.StatusId
                              ?? throw new FiixApiException("İş emrinin mevcut durumu okunamadı.");
                }

                var gonderilen = await isEmirleri.CompleteAsync(fwo, durumId.Value, not,
                    istek.Secim == FiixKapanisSecimi.Kapat ? tamamlayanId : null, tamamlanma, ct);

                // BY Takip kaydını hemen güncelle (bir sonraki senkron da Fiix'ten doğrular)
                w.TamamlamaNotu = not;
                if (istek.Secim == FiixKapanisSecimi.Kapat)
                {
                    w.OpenWorkAcik = false;
                    w.KapanmaTespitZamani = DateTime.Now;
                    w.ArizaBitisi = tamamlanma;
                    w.Bakimci = istek.KullaniciGorunenAd;
                }

                var ozet = istek.Secim == FiixKapanisSecimi.Kapat ? "kapatıldı" : "tamamlama notu yazıldı";
                sonuclar.Add(new FiixKapatmaSonucu(kod, true, ozet));
                await audit.LogAsync(AuditAction.FiixWorkOrderUpdated, istek.KullaniciId, istek.KullaniciAdi,
                    details: $"Fiix iş emri {kod} {ozet} ({damga}) · alanlar: {string.Join(", ", gonderilen)}");
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException)
            {
                sonuclar.Add(new FiixKapatmaSonucu(kod, false, ex.Message));
                await audit.LogAsync(AuditAction.FiixWorkOrderUpdated, istek.KullaniciId, istek.KullaniciAdi, success: false,
                    details: $"Fiix iş emri {kod} güncellenemedi ({damga}): {ex.Message}");
                logger.LogWarning(ex, "Fiix iş emri {Kod} güncellenemedi", kod);
            }
        }

        if (istek.Secim == FiixKapanisSecimi.Kapat)
            olumsuzluk.OpenWorkKapandiUyarisi = false;
        await db.SaveChangesAsync(ct);
        olumsuzluklar.DegistiBildir();
        return sonuclar;
    }

    /// <summary>İş emrinin tamamlanmamış görevlerini tamamlandı olarak işaretler (Fiix kapatmayı buna bağlıyorsa).</summary>
    private async Task GorevleriTamamlaAsync(FiixConnection ayar, long woId, long? tamamlayanId, DateTime zaman,
        string? not, CancellationToken ct)
    {
        var filtre = new object[] { new { ql = "intWorkOrderID = ? and dtmDateCompleted is null", parameters = new object[] { woId } } };
        var gorevler = await fiix.FindAllAsync(ayar, "WorkOrderTask", "id", filtre, ct: ct);
        foreach (var g in gorevler)
        {
            if (FiixJson.Long(g, "id") is not long gid) continue;
            var obj = new Dictionary<string, object?>
            {
                ["id"] = gid,
                ["className"] = "WorkOrderTask",
                ["dtmDateCompleted"] = FiixJson.ToEpochMs(zaman)
            };
            var alanlar = new List<string> { "dtmDateCompleted" };
            if (tamamlayanId is not null)
            {
                obj["intCompletedByUserID"] = tamamlayanId;
                alanlar.Add("intCompletedByUserID");
            }
            if (!string.IsNullOrWhiteSpace(not))
            {
                obj["strTaskNotesCompletion"] = not.Trim();
                alanlar.Add("strTaskNotesCompletion");
            }
            using var _ = await fiix.SendAsync(ayar, FiixService.Change("WorkOrderTask", string.Join(",", alanlar), obj), ct);
        }
    }
}

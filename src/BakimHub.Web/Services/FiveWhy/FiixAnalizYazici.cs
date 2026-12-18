using System.Text.Json;
using BakimHub.Web.Services.Fiix;
using Microsoft.Extensions.Options;

namespace BakimHub.Web.Services.FiveWhy;

public sealed record FiixYazimSonucu(bool Basarili, bool Yazildi, string Mesaj);

/// <summary>
/// Tamamlanan analizin sorun kodunu, neden açıklamasını, neden kodunu, aksiyon kodunu ve çözümünü Fiix'teki iş emrine
/// yazar. Fiix'te dolu olan alanlara dokunmaz; Fiix'te bulunamayan alan ya da kod atlanır.
/// Alan adları kiracıda doğrulanmadığı için önce iş emri okunur ve hangi alanların var olduğu bulunur.
/// </summary>
public sealed class FiixAnalizYazici(
    FiixService fiix,
    FiixKodServisi kodlar,
    IOptionsMonitor<FiveWhyAyarlari> ayarlar,
    ILogger<FiixAnalizYazici> logger)
{
    // Fiix iş emrindeki arıza kodu alanları (Genel: Sorun Kodu; Tamamlama: Neden Kodu, Aksiyon Kodu)
    private const string ProblemKoduAlani = "intRCAProblemID";
    private const string NedenKoduAlani = "intRCACauseID";
    private const string AksiyonKoduAlani = "intRCAActionID";
    // Tamamlama sekmesindeki kısa metinler: adları doğrulanmadı, iş emrinde var olan ilk aday kullanılır
    private static readonly string[] NedenMetniAdaylari = { "strRCACause", "strRootCause", "strCause", "strCauseDescription" };
    private static readonly string[] CozumMetniAdaylari = { "strRCAAction", "strSolution", "strResolution", "strActionDescription" };

    public async Task<FiixYazimSonucu> YazAsync(FiveWhyAnalizi a, CancellationToken ct = default)
    {
        var ay = ayarlar.CurrentValue;
        if (a.FiixIsEmriId is not long woId)
            return new(false, false, "Analiz bir Fiix iş emrine bağlı değil (duruş kaydında iş emri yok); Fiix'e yazılmadı.");

        var s = await fiix.GetSettingsAsync();
        if (s is null || string.IsNullOrEmpty(s.ProtectedSecret) || !s.IsEnabled)
            return new(false, false, "Fiix bağlantısı tanımlı değil ya da kapalı; Fiix'e yazılmadı.");

        var nedenAdaylari = Adaylar(ay.FiixNedenMetniAlani, NedenMetniAdaylari);
        var cozumAdaylari = Adaylar(ay.FiixCozumMetniAlani, CozumMetniAdaylari);
        var isEmriAdi = a.IsEmriKodu is null ? $"#{woId}" : $"WO {a.IsEmriKodu}";

        try
        {
            // 1) İş emrinin güncel değerleri ve bu kiracıda var olan alanlar
            var ozel = OzelHedefler(a, ay.FiixOzelAlanlar);
            var istege = new[] { ProblemKoduAlani, NedenKoduAlani, AksiyonKoduAlani }.Concat(nedenAdaylari).Concat(cozumAdaylari)
                .Concat(ozel.Select(o => o.Alan)).Distinct().ToArray();
            var filtre = new object[] { new { ql = "id = ?", parameters = new object[] { woId } } };
            var (kayitlar, destek, _) = await fiix.FindAllWithFallbackAsync(s, "WorkOrder", new[] { "id" }, istege, filtre, maxTotal: 1, ct: ct);
            if (kayitlar.Count == 0)
                return new(false, false, $"{isEmriAdi} Fiix'te bulunamadı; Fiix'e yazılmadı.");
            var wo = kayitlar[0];

            var obj = new Dictionary<string, object?> { ["id"] = woId, ["className"] = "WorkOrder" };
            var alanlar = new List<string>();
            var yazilan = new List<string>();
            var atlanan = new List<string>();

            // 2) Kodlar (id ile)
            await KodAsync(KodTuru.Problem, ProblemKoduAlani, a.ProblemKodu, "sorun kodu");
            await KodAsync(KodTuru.Neden, NedenKoduAlani, a.NedenKodu, "neden kodu");
            await KodAsync(KodTuru.Aksiyon, AksiyonKoduAlani, a.AksiyonKodu, "aksiyon kodu");

            // 3) Kısa metinler
            Metin(nedenAdaylari, a.NedenAciklamasi, "neden açıklaması");
            Metin(cozumAdaylari, a.Cozum, "çözüm");

            // 4) Özel sekmesi (WHY 1-5, Solution, Plan ...): ayarda adı verilen alanlar
            foreach (var (alan, deger, ad) in ozel)
                Metin(new[] { alan }, deger, ad);
            if (ozel.Count == 0)
                atlanan.Add("Özel sekmesi (WHY 1-5, Solution, Plan): alan adları ayarlanmadı (FiveWhy:FiixOzelAlanlar)");

            if (alanlar.Count == 0)
            {
                var neden = atlanan.Count > 0 ? " (" + string.Join("; ", atlanan) + ")" : "";
                return new(true, false, $"{isEmriAdi}: Fiix'e yazılacak yeni bilgi yok{neden}.");
            }

            using (await fiix.SendAsync(s, FiixService.Change("WorkOrder", string.Join(",", alanlar), obj), ct)) { }

            // 5) Doğrulama: Fiix'ten geri oku, gerçekten dolan alanları say
            var bos = new List<string>();
            var geri = await fiix.FindAllAsync(s, "WorkOrder", "id," + string.Join(",", alanlar), filtre, ct: ct);
            if (geri.Count > 0)
            {
                for (var i = 0; i < alanlar.Count; i++)
                {
                    var alan = alanlar[i];
                    var dolu = alan.StartsWith("int", StringComparison.Ordinal)
                        ? FiixJson.Long(geri[0], alan) is > 0
                        : !string.IsNullOrWhiteSpace(FiixJson.Str(geri[0], alan));
                    if (!dolu) bos.Add(yazilan[i]);
                }
            }
            var dogrulanan = yazilan.Except(bos).ToList();
            var mesaj = dogrulanan.Count > 0 ? $"{isEmriAdi}: {string.Join(", ", dogrulanan)} Fiix'e yazıldı (geri okunarak doğrulandı)." : $"{isEmriAdi}:";
            if (bos.Count > 0) mesaj += $" Fiix isteği kabul etti ama şu alanlar boş kaldı: {string.Join(", ", bos)}.";
            if (atlanan.Count > 0) mesaj += " Yazılmayan: " + string.Join("; ", atlanan) + ".";
            logger.LogInformation("5 Why analizi #{Id} Fiix'e yazıldı: {Mesaj}", a.Id, mesaj);
            return new(bos.Count == 0, dogrulanan.Count > 0, mesaj);

            async Task KodAsync(KodTuru tur, string alan, string? deger, string ad)
            {
                if (string.IsNullOrWhiteSpace(deger)) return;
                if (!destek.Contains(alan)) { atlanan.Add($"{ad}: Fiix'te alan bulunamadı"); return; }
                if (FiixJson.Long(wo, alan) is > 0) { atlanan.Add($"{ad}: Fiix'te zaten dolu"); return; }
                var id = await kodlar.IdBulAsync(tur, deger, ct);
                if (id is null) { atlanan.Add($"{ad}: \"{KodMetni.Parcala(deger).Kod}\" Fiix kod listesinde bulunamadı"); return; }
                obj[alan] = id.Value;
                alanlar.Add(alan);
                yazilan.Add(ad);
            }

            void Metin(string[] adaylar, string? deger, string ad)
            {
                if (string.IsNullOrWhiteSpace(deger)) return;
                var alan = adaylar.FirstOrDefault(destek.Contains);
                if (alan is null) { atlanan.Add($"{ad}: Fiix'te alan bulunamadı ({string.Join(" / ", adaylar)})"); return; }
                if (!string.IsNullOrWhiteSpace(FiixJson.Str(wo, alan))) { atlanan.Add($"{ad}: Fiix'te zaten dolu"); return; }
                var en = Math.Clamp(ay.FiixMetinEnFazla, 20, 4000);
                var metin = deger.Trim().Replace("\r", "").Replace('\n', ' ');
                obj[alan] = metin.Length <= en ? metin : metin[..(en - 1)].TrimEnd() + "…";
                alanlar.Add(alan);
                yazilan.Add(ad);
            }
        }
        catch (FiixApiException ex)
        {
            logger.LogWarning(ex, "5 Why analizi #{Id} Fiix'e yazılamadı", a.Id);
            return new(false, false, $"{isEmriAdi} Fiix'e yazılamadı: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return new(false, false, $"Fiix'e ulaşılamadı: {ex.Message}");
        }
    }

    /// <summary>Özel alan adı → yazılacak değer.</summary>
    private static List<(string Alan, string? Deger, string Ad)> OzelHedefler(FiveWhyAnalizi a, FiixOzelAlanAyarlari o)
    {
        var plan = string.Join(" · ", new[]
        {
            a.OnleyiciFaaliyet?.Trim(),
            string.IsNullOrWhiteSpace(a.Sorumlu) ? null : "Sorumlu: " + a.Sorumlu.Trim(),
            a.Termin is { } t ? "Termin: " + t.ToString("dd.MM.yyyy") : null
        }.Where(x => !string.IsNullOrWhiteSpace(x)));

        return new List<(string, string?, string)>
            {
                (o.ArizaAciklamasi ?? "", a.ProblemTanimi, "arıza tanımı"),
                (o.Neden1 ?? "", a.Neden1, "WHY 1"),
                (o.Neden2 ?? "", a.Neden2, "WHY 2"),
                (o.Neden3 ?? "", a.Neden3, "WHY 3"),
                (o.Neden4 ?? "", a.Neden4, "WHY 4"),
                (o.Neden5 ?? "", a.Neden5, "WHY 5"),
                (o.Cozum ?? "", a.Cozum, "Solution"),
                (o.Plan ?? "", plan, "uygulama planı")
            }
            .Where(x => !string.IsNullOrWhiteSpace(x.Item1))
            .Select(x => (x.Item1.Trim(), x.Item2, x.Item3))
            .ToList();
    }

    private static string[] Adaylar(string? ayar, string[] varsayilan) =>
        string.IsNullOrWhiteSpace(ayar) ? varsayilan : new[] { ayar.Trim() };
}

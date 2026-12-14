using BakimHub.Web.Services.Fiix;
using BakimHub.Web.Services.HavaKacak;
using BakimHub.Web.Services.IsEmri;

namespace BakimHub.Web.Endpoints;

/// <summary>Fiix İş Emri modülü: güncel Fiix listeleriyle doldurulmuş Excel şablonunu indirme.</summary>
public static class IsEmriEndpoints
{
    public static void MapIsEmriEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/is-emri/sablon.xlsx", async (HttpContext http, FiixIsEmriServisi servis, ILoggerFactory lf) =>
        {
            if (!await servis.YetkiliMiAsync(http.User)) return Results.Forbid();

            IsEmriListeleri? listeler = null;
            HavaKacakVarlikServisi.Agac? agac = null;
            try
            {
                listeler = await servis.ListelerAsync(ct: http.RequestAborted);
                agac = await servis.AgacAsync(http.RequestAborted);
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException)
            {
                // Fiix'e ulaşılamasa da boş listeli şablon verilir
                lf.CreateLogger("IsEmri").LogWarning(ex, "Şablon için Fiix listeleri alınamadı");
            }

            var icerik = IsEmriExcel.SablonOlustur(listeler, agac, servis.Ayar.EtkinGorevTurleri);
            return Results.File(icerik,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Fiix-Toplu-Is-Emri-Sablonu-{DateTime.Now:yyyyMMdd}.xlsx");
        }).RequireAuthorization();
    }
}

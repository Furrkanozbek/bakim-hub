using BakimHub.Web.Data;
using BakimHub.Web.Services;
using BYTakip.Infrastructure;
using BYTakip.Infrastructure.DisaAktarma;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace BakimHub.Web.Endpoints;

public static class HubEndpoints
{
    public static void MapHubEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Güvenli çıkış (antiforgery korumalı POST).
        endpoints.MapPost("/Account/Logout", async (
            HttpContext http,
            SignInManager<AppUser> signInManager,
            AuditService audit,
            [FromForm] string? returnUrl) =>
        {
            if (http.User.Identity?.IsAuthenticated == true)
                await audit.LogHttpAsync(AuditAction.Logout, http);
            await signInManager.SignOutAsync();
            return TypedResults.LocalRedirect("~/Account/Login");
        });

        // Uygulama başlatıcı: Hub'dan alt uygulamaya her geçiş buradan yapılır.
        // Yetki kontrolü + audit burada; Faz 3/4'te token üretimi ve kimlik enjeksiyonu da buraya eklenecek.
        endpoints.MapGet("/launch/{id:int}", async (
            int id,
            HttpContext http,
            AppCatalogService catalog,
            AuditService audit,
            UserManager<AppUser> userManager) =>
        {
            var userId = http.User.GetUserId();
            var user = userId is null ? null : await userManager.FindByIdAsync(userId);
            if (user is null || !user.IsActive)
                return Results.Redirect("/Account/Login");

            var app = await catalog.GetUserAppAsync(user.Id, id);
            if (app is null)
            {
                await audit.LogHttpAsync(AuditAction.AppLaunchDenied, http, success: false, applicationId: id,
                    details: "Yetkisiz veya pasif uygulama");
                return Results.Redirect("/Account/AccessDenied");
            }

            await audit.LogHttpAsync(AuditAction.AppLaunch, http, applicationId: app.Id,
                details: $"{app.Name} ({app.IntegrationType}, {app.OpenMode})");

            return app.IntegrationType switch
            {
                // TODO Faz 3: kısa ömürlü + tek kullanımlık (nonce) imzalı JWT üretip hedef uygulamanın
                //             /hub-sso?token=... uç noktasına yönlendir.
                IntegrationType.HubJwt => Results.Redirect(app.Url),
                // TODO Faz 3: ortak domain cookie'si yaz ve yönlendir.
                IntegrationType.SharedCookie => Results.Redirect(app.Url),
                // TODO Faz 4: SSO/API token yönlendirmesi.
                IntegrationType.ExternalSso => Results.Redirect(app.Url),
                // TODO Faz 4: kayıtlı kimlik bilgisiyle otomatik giriş adaptörü (reverse-proxy / eklenti).
                IntegrationType.CredentialInjection => Results.Redirect(app.Url),
                _ => Results.Redirect(app.Url)
            };
        }).RequireAuthorization();

        // BY Olumsuzluk Takip: filtrelenmiş listeyi Excel olarak indir (/by/disa-aktar/olumsuzluklar.xlsx?makina=BY3&durum=acik …)
        endpoints.MapGet("/by/disa-aktar/olumsuzluklar.xlsx", async (HttpRequest istek, OlumsuzlukServisi servis) =>
        {
            var filtre = OlumsuzlukFiltresi.Coz(ad => istek.Query.TryGetValue(ad, out var v) ? v.ToString() : null);
            var bugun = DateTime.Today;
            var kayitlar = filtre.Uygula(await servis.TumuAsync(), bugun).ToList();
            var icerik = ExcelDisaAktarici.Olustur(kayitlar, bugun);
            return Results.File(icerik,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"BY-Olumsuzluklar-{DateTime.Now:yyyyMMdd-HHmm}.xlsx");
        }).RequireAuthorization();
    }
}

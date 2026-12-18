using BakimHub.Web.Data;
using BakimHub.Web.Services;
using BakimHub.Web.Services.HavaKacak;
using Microsoft.AspNetCore.Antiforgery;

namespace BakimHub.Web.Endpoints;

/// <summary>
/// QR hava kaçak formunun (/hk) kullandığı JSON uç noktaları. Form telefonda, Blazor bağlantısı (SignalR) gerektirmeden
/// çalışsın diye sade HTML + fetch ile yazıldı. Giriş zorunlu değilse anonim erişilir; gönderim antiforgery + IP başına
/// hız sınırı + günlük limit ile korunur.
/// </summary>
public static class HavaKacakEndpoints
{
    public const string HizSiniriPolitikasi = "hava-kacak";

    public static void MapHavaKacakEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/hk/api");

        // Bir düğüm ve çocukları (ust boşsa ağacın başı)
        g.MapGet("/agac", async (long? ust, HttpContext http, HavaKacakVarlikServisi varliklar, HavaKacakServisi servis) =>
        {
            if (await GirisGerekirAsync(http, servis)) return Results.Unauthorized();

            var agac = await varliklar.AgacAsync(http.RequestAborted);
            if (agac.Dugumler.Count == 0)
                return Results.Json(new { hazir = false, hata = varliklar.Durum.Hata ?? "Ekipman listesi henüz Fiix'ten alınamadı." });

            ust ??= agac.BaslangicUstu();
            var dugum = ust is long u ? agac.Bul(u) : null;
            var cocuklar = agac.Cocuklar(dugum?.Id);
            return Results.Json(new
            {
                hazir = true,
                dugum = dugum is null ? null : new
                {
                    id = dugum.Id,
                    ad = agac.GorunenAd(dugum),
                    kod = dugum.Kod,
                    tur = HavaKacakMetinleri.Of(dugum.Tur, agac.AltEkipmanMi(dugum)),
                    yol = agac.Yol(dugum.Id).Select(y => new { id = y.Id, ad = agac.GorunenAd(y) }),
                    sonBildirim = await servis.SonBildirimSayisiAsync(dugum.Id)
                },
                cocuklar = cocuklar.Select(c => new
                {
                    id = c.Id,
                    ad = agac.GorunenAd(c),
                    kod = c.Kod,
                    tur = HavaKacakMetinleri.Of(c.Tur, agac.AltEkipmanMi(c)),
                    cocukSayisi = agac.CocukSayisi(c.Id)
                })
            });
        });

        // Kısım → Makine → Alt ekipman açılır listeleri
        g.MapGet("/kisimlar", async (HttpContext http, HavaKacakVarlikServisi varliklar, HavaKacakServisi servis) =>
        {
            if (await GirisGerekirAsync(http, servis)) return Results.Unauthorized();
            var agac = await varliklar.AgacAsync(http.RequestAborted);
            if (agac.Dugumler.Count == 0)
                return Results.Json(new { hazir = false, hata = varliklar.Durum.Hata ?? "Ekipman listesi henüz Fiix'ten alınamadı." });
            return Results.Json(new
            {
                hazir = true,
                kisimlar = agac.Kisimlar.Select(k => new { id = k.Id, ad = k.Ad, makineSayisi = agac.Makineler(k.Id).Count }) // Hub adları (KisimAdlari)
            });
        });

        g.MapGet("/makineler", async (long kisim, HttpContext http, HavaKacakVarlikServisi varliklar, HavaKacakServisi servis) =>
        {
            if (await GirisGerekirAsync(http, servis)) return Results.Unauthorized();
            var agac = await varliklar.AgacAsync(http.RequestAborted);
            return Results.Json(agac.Makineler(kisim).Select(m => new { id = m.Id, ad = m.Ad, kod = m.Kod, altSayisi = agac.CocukSayisi(m.Id) }));
        });

        g.MapGet("/alt", async (long makine, HttpContext http, HavaKacakVarlikServisi varliklar, HavaKacakServisi servis) =>
        {
            if (await GirisGerekirAsync(http, servis)) return Results.Unauthorized();
            var agac = await varliklar.AgacAsync(http.RequestAborted);
            return Results.Json(agac.AltEkipmanlar(makine).Select(a => new { id = a.Dugum.Id, ad = a.Dugum.Ad, kod = a.Dugum.Kod, yol = a.Yol }));
        });

        // QR ya da arama sonucundaki kaydın kısım / makine / alt ekipman karşılığı
        g.MapGet("/konum", async (long id, HttpContext http, HavaKacakVarlikServisi varliklar, HavaKacakServisi servis) =>
        {
            if (await GirisGerekirAsync(http, servis)) return Results.Unauthorized();
            var agac = await varliklar.AgacAsync(http.RequestAborted);
            if (agac.Bul(id) is null) return Results.Json(new { bulundu = false });
            var k = agac.Konum(id);
            return Results.Json(new
            {
                bulundu = true,
                kisimId = k.Kisim?.Id,
                makineId = k.Makine?.Id,
                makine = k.Makine is null ? null : new { id = k.Makine.Id, ad = k.Makine.Ad, kod = k.Makine.Kod },
                altId = k.AltEkipman?.Id
            });
        });

        g.MapGet("/ara", async (string? q, HttpContext http, HavaKacakVarlikServisi varliklar, HavaKacakServisi servis) =>
        {
            if (await GirisGerekirAsync(http, servis)) return Results.Unauthorized();
            var agac = await varliklar.AgacAsync(http.RequestAborted);
            return Results.Json(agac.Ara(q, 30).Select(d => new
            {
                id = d.Id,
                ad = agac.GorunenAd(d),
                kod = d.Kod,
                tur = HavaKacakMetinleri.Of(d.Tur, agac.AltEkipmanMi(d)),
                yol = agac.GorunenYol(d.Id),
                cocukSayisi = agac.CocukSayisi(d.Id)
            }));
        });

        g.MapPost("/bildirim", async (HttpContext http, IAntiforgery antiforgery, HavaKacakServisi servis) =>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Hata("Sayfanın süresi dolmuş. Sayfayı yenileyip tekrar gönderin (girdiğiniz bilgiler korunur).");
            }
            if (!http.Request.HasFormContentType) return Hata("Geçersiz istek.");

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (!long.TryParse(form["varlikId"], out var varlikId))
                return Hata("Kaçağın olduğu yeri (departman, makine ya da alt ekipman) seçin.");
            if (!Enum.TryParse<KacakSiddeti>(form["siddet"], out var siddet) || !Enum.IsDefined(siddet))
                return Hata("Kaçağın şiddetini seçin.");
            if (!Enum.TryParse<KacakNoktasi>(form["nokta"], out var nokta) || !Enum.IsDefined(nokta))
                return Hata("Kaçak noktasını seçin.");

            var fotolar = new List<YuklenenFoto>();
            foreach (var f in form.Files.GetFiles("foto").Take(HavaKacakServisi.EnFazlaFoto + 1))
            {
                if (f.Length == 0) continue;
                if (f.Length > HavaKacakServisi.EnBuyukFotoBoyutu)
                    return Hata($"\"{f.FileName}\" çok büyük (en fazla {HavaKacakServisi.EnBuyukFotoBoyutu / 1024 / 1024} MB).");
                using var ms = new MemoryStream((int)f.Length);
                await f.CopyToAsync(ms, http.RequestAborted);
                var bayt = ms.ToArray();
                var tur = HavaKacakServisi.ResimTuru(bayt);
                if (tur is null) return Hata($"\"{f.FileName}\" bir fotoğraf değil (JPEG, PNG, WEBP veya HEIC olmalı).");
                fotolar.Add(new YuklenenFoto(f.FileName, tur, bayt));
            }

            var kullanici = http.User.Identity?.IsAuthenticated == true ? http.User : null;
            var sonuc = await servis.BildirAsync(new BildirimIstegi(
                IstemciAnahtari: form["anahtar"],
                VarlikId: varlikId,
                Siddet: siddet,
                Nokta: nokta,
                Aciklama: form["aciklama"],
                BildirenAdi: form["ad"],
                BildirenTelefon: form["telefon"],
                QrIleAcildi: form["qr"] == "1",
                Fotolar: fotolar,
                HubKullaniciId: kullanici?.GetUserId(),
                HubKullaniciAdi: kullanici?.Identity?.Name,
                HubGorunenAd: kullanici?.GetDisplayName(),
                IpAdresi: http.Connection.RemoteIpAddress?.ToString()), http.RequestAborted);

            return Results.Json(new
            {
                ok = sonuc.Basarili,
                mesaj = sonuc.Mesaj,
                kayitNo = sonuc.KayitNo,
                isEmri = sonuc.IsEmriKodu,
                durum = sonuc.Durum?.ToString()
            }, statusCode: sonuc.Basarili ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
        }).RequireRateLimiting(HizSiniriPolitikasi);
    }

    private static IResult Hata(string mesaj)
        => Results.Json(new { ok = false, mesaj }, statusCode: StatusCodes.Status400BadRequest);

    private static async Task<bool> GirisGerekirAsync(HttpContext http, HavaKacakServisi servis)
        => http.User.Identity?.IsAuthenticated != true && (await servis.AyarAsync()).GirisZorunlu;
}

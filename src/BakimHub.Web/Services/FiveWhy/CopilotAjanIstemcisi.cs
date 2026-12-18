using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace BakimHub.Web.Services.FiveWhy;

/// <summary>Ajanla yapılan bir görüşmenin sonucu.</summary>
public sealed record AjanYaniti(bool Basarili, string Metin, TimeSpan Sure);

/// <summary>
/// Copilot Studio'da kurulan ajana Bot Framework Direct Line 3.0 ile mesaj gönderir ve yanıtı bekler.
/// Hub sunucusundan çağrılır; kullanıcının Microsoft hesabıyla giriş gerekmez (ajanın kimlik doğrulaması
/// "Kimlik doğrulama yok" + web kanalı güvenliği gizli anahtarı). Her istekte yeni bir konuşma açılır.
/// </summary>
public sealed class CopilotAjanIstemcisi(
    IHttpClientFactory http,
    IOptionsMonitor<FiveWhyAyarlari> ayarlar,
    ILogger<CopilotAjanIstemcisi> logger)
{
    public const string HttpClientName = "copilot-directline";
    private const string KullaniciId = "bakim-hub";

    public CopilotAjanAyarlari Ayar => ayarlar.CurrentValue.Copilot;
    public bool Hazir => Ayar.Hazir;

    public async Task<AjanYaniti> SorAsync(string metin, CancellationToken ct = default)
    {
        var a = Ayar;
        var sayac = Stopwatch.StartNew();
        if (!a.Hazir)
            return new(false, "Copilot ajanı ayarlanmamış (FiveWhy:Copilot).", sayac.Elapsed);

        using var zaman = CancellationTokenSource.CreateLinkedTokenSource(ct);
        zaman.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(a.ZamanAsimiSaniye, 10, 300)));
        var t = zaman.Token;
        var c = http.CreateClient(HttpClientName);
        var taban = a.DirectLineAdresi.TrimEnd('/') + "/v3/directline";

        try
        {
            // 1) Kimlik: web kanalı gizli anahtarı ya da token uç noktası
            string anahtar;
            if (!string.IsNullOrWhiteSpace(a.Gizli))
                anahtar = a.Gizli.Trim();
            else
            {
                using var tokenYaniti = await c.GetAsync(a.TokenAdresi, t);
                var tokenGovde = await tokenYaniti.Content.ReadAsStringAsync(t);
                if (!tokenYaniti.IsSuccessStatusCode)
                    return new(false, $"Token alınamadı ({(int)tokenYaniti.StatusCode}). Token uç noktasını kontrol edin.", sayac.Elapsed);
                anahtar = JsonNode.Parse(tokenGovde)?["token"]?.GetValue<string>()
                          ?? throw new InvalidOperationException("Token uç noktası token döndürmedi.");
            }

            // 2) Konuşma başlat
            using var baslat = new HttpRequestMessage(HttpMethod.Post, taban + "/conversations");
            baslat.Headers.Authorization = new AuthenticationHeaderValue("Bearer", anahtar);
            using var baslatYaniti = await c.SendAsync(baslat, t);
            var baslatGovde = await baslatYaniti.Content.ReadAsStringAsync(t);
            if (!baslatYaniti.IsSuccessStatusCode)
                return new(false, HataMetni("Konuşma başlatılamadı", (int)baslatYaniti.StatusCode, baslatGovde), sayac.Elapsed);
            var konusma = JsonNode.Parse(baslatGovde)!;
            var konusmaId = konusma["conversationId"]!.GetValue<string>();
            var token = konusma["token"]?.GetValue<string>() ?? anahtar;

            // 3) Mesajı gönder
            var aktivite = new JsonObject
            {
                ["type"] = "message",
                ["from"] = new JsonObject { ["id"] = KullaniciId, ["name"] = "Bakım Hub" },
                ["locale"] = "tr-TR",
                ["text"] = metin
            };
            using var gonder = new HttpRequestMessage(HttpMethod.Post, $"{taban}/conversations/{konusmaId}/activities")
            {
                Content = new StringContent(aktivite.ToJsonString(), Encoding.UTF8, "application/json")
            };
            gonder.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var gonderYaniti = await c.SendAsync(gonder, t);
            var gonderGovde = await gonderYaniti.Content.ReadAsStringAsync(t);
            if (!gonderYaniti.IsSuccessStatusCode)
                return new(false, HataMetni("Mesaj gönderilemedi", (int)gonderYaniti.StatusCode, gonderGovde), sayac.Elapsed);
            var gonderilenId = JsonNode.Parse(gonderGovde)?["id"]?.GetValue<string>();

            // 4) Yanıtı bekle (Direct Line'da sorgulama; ajan birden çok mesaj gönderebilir)
            string? watermark = null;
            var parcalar = new List<string>();
            DateTime? sonMesaj = null;
            while (true)
            {
                await Task.Delay(parcalar.Count == 0 ? 1000 : 700, t);
                var adres = $"{taban}/conversations/{konusmaId}/activities" + (watermark is null ? "" : $"?watermark={Uri.EscapeDataString(watermark)}");
                using var oku = new HttpRequestMessage(HttpMethod.Get, adres);
                oku.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var okuYaniti = await c.SendAsync(oku, t);
                var okuGovde = await okuYaniti.Content.ReadAsStringAsync(t);
                if (!okuYaniti.IsSuccessStatusCode)
                    return new(false, HataMetni("Yanıt okunamadı", (int)okuYaniti.StatusCode, okuGovde), sayac.Elapsed);

                var kume = JsonNode.Parse(okuGovde)!;
                watermark = kume["watermark"]?.GetValue<string>() ?? watermark;
                var bitti = false;
                foreach (var ak in kume["activities"]?.AsArray() ?? new JsonArray())
                {
                    if (ak is null || ak["from"]?["id"]?.GetValue<string>() == KullaniciId) continue;
                    var tur = ak["type"]?.GetValue<string>();
                    if (tur == "endOfConversation") { bitti = true; continue; }
                    if (tur != "message") continue;
                    // Karşılama mesajları bizim mesajımıza yanıt değildir
                    var yanitId = ak["replyToId"]?.GetValue<string>();
                    if (gonderilenId is not null && yanitId is not null && yanitId != gonderilenId) continue;
                    var yazi = ak["text"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(yazi)) continue;
                    parcalar.Add(yazi.Trim());
                    sonMesaj = DateTime.UtcNow;
                }

                if (parcalar.Count == 0 && !bitti) continue;
                var birlesik = string.Join("\n\n", parcalar);
                // JSON geldiyse ya da ajan 4 sn'dir sustuysa yanıt tamamdır
                if (bitti || CopilotAnalizIstemi.JsonVarMi(birlesik)
                    || (sonMesaj is not null && DateTime.UtcNow - sonMesaj > TimeSpan.FromSeconds(4)))
                {
                    logger.LogInformation("Copilot ajanı {Sure} ms'de yanıt verdi ({Uzunluk} karakter)", sayac.ElapsedMilliseconds, birlesik.Length);
                    return new(true, birlesik, sayac.Elapsed);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, $"Ajan {a.ZamanAsimiSaniye} saniyede yanıt vermedi.", sayac.Elapsed);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Copilot Direct Line bağlantı hatası");
            return new(false, $"Direct Line'a ulaşılamadı ({a.DirectLineAdresi}): {ex.Message}. Sunucunun bu adrese çıkışı açık mı?", sayac.Elapsed);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException)
        {
            logger.LogWarning(ex, "Copilot Direct Line yanıtı işlenemedi");
            return new(false, "Ajanın yanıtı işlenemedi: " + ex.Message, sayac.Elapsed);
        }
    }

    private static string HataMetni(string ne, int kod, string govde)
    {
        var ipucu = kod switch
        {
            401 or 403 => " Gizli anahtar yanlış ya da yenilenmiş olabilir; Direct Line adresini (europe / genel) de kontrol edin.",
            404 => " Ajan yayımlanmamış ya da Direct Line adresi bölgeyle uyuşmuyor olabilir.",
            429 => " Çok sık istek; biraz sonra deneyin.",
            _ => ""
        };
        var ozet = govde.Length > 200 ? govde[..200] + "…" : govde;
        return $"{ne} (HTTP {kod}).{ipucu} {ozet}".Trim();
    }
}

/// <summary>
/// Ajana gönderilen istem ve ajanın JSON yanıtının <see cref="KokNedenOnerisi"/>'ne çevrilmesi.
/// 5 Neden'i ekip girer; ajan zinciri değerlendirir, kök nedeni, kategoriyi, kodları ve önleyici faaliyeti önerir.
/// </summary>
public static class CopilotAnalizIstemi
{
    /// <summary>Copilot Studio ajanının talimatı bu etiketi tanır (docs/copilot-ajani.md).</summary>
    public const string Etiket = "[BAKIM-HUB-KOKNEDEN]";

    public static string Olustur(FiveWhyAnalizi a, IEnumerable<BenzerAnaliz> benzerler, KodListeleri kodlar)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Etiket);
        sb.AppendLine("Bakım ekibinin girdiği 5 Neden zincirini değerlendir; kök nedeni, kategoriyi, kodları ve önleyici faaliyeti öner. Yalnız JSON döndür.");
        sb.AppendLine("""Şema: {"kokNeden":"…","kategori":"…","problemKodu":"…","nedenKodu":"…","aksiyonKodu":"…","nedenAciklamasi":"…","cozum":"…","onleyici":"…","uyarilar":["…"]}""");
        sb.AppendLine();
        Satir(sb, "Kısım", a.KisimAdi);
        Satir(sb, "Makine", Birlestir(a.MakineAdi, a.MakineKodu));
        Satir(sb, "Ekipman", Birlestir(a.VarlikAdi, a.VarlikKodu));
        Satir(sb, "Bakım tipi", a.BakimTipi);
        Satir(sb, "Duruş", $"{a.DurusDakika} dakika ({a.DurusBaslangic:dd.MM.yyyy HH:mm})");
        Satir(sb, "Arıza açıklaması (Fiix)", a.ArizaAciklamasi);
        Satir(sb, "Problem tanımı (ekip)", a.ProblemTanimi);
        sb.AppendLine("5 Neden (ekip):");
        var sira = 0;
        foreach (var neden in a.Nedenler().Where(x => !string.IsNullOrWhiteSpace(x)))
            sb.AppendLine($"{++sira}. {Kisa(neden, 500)}");
        Satir(sb, "Ekibin yazdığı kök neden", a.KokNeden);
        Satir(sb, "Yapılan çözüm (ekip)", a.Cozum);
        Satir(sb, "Fiix'teki neden açıklaması", a.FiixNeden);
        Satir(sb, "Fiix'teki çözüm açıklaması", a.FiixCozum);
        Satir(sb, "Tamamlama notları (Fiix)", a.FiixTamamlamaNotu);
        Satir(sb, "Duruş nedeni (Fiix)", a.FiixDurusNedeni);
        Satir(sb, "Teknisyenin Fiix'te seçtiği problem kodu", a.FiixProblemKodu);
        Satir(sb, "Teknisyenin Fiix'te seçtiği neden kodu", a.FiixNedenKodu);
        Satir(sb, "Teknisyenin Fiix'te seçtiği aksiyon kodu", a.FiixAksiyonKodu);

        sb.AppendLine();
        sb.AppendLine("Kod listeleri \"KOD - Açıklama\" biçimindedir; seçtiğin öğeyi listedeki yazılışıyla aynen döndür.");
        Liste(sb, "Problem kodları", kodlar.Problem);
        Liste(sb, "Neden kodları", kodlar.Neden);
        Liste(sb, "Aksiyon kodları", kodlar.Aksiyon);

        var ornekler = benzerler.Take(3).ToList();
        if (ornekler.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Fabrikadaki benzer, tamamlanmış analizler (sınıflandırma tarzı için örnek):");
            foreach (var b in ornekler)
            {
                var x = b.Analiz;
                sb.AppendLine($"- {x.MakineAdi ?? x.VarlikAdi}: kök neden = {Kisa(x.KokNeden, 160)}; kategori = {x.KokNedenKategorisi ?? "-"}; "
                              + $"aksiyon kodu = {x.AksiyonKodu ?? "-"}; önleyici = {Kisa(x.OnleyiciFaaliyet, 160)}");
            }
        }
        return sb.ToString();
    }

    public static bool JsonVarMi(string metin)
    {
        var bas = metin.IndexOf('{');
        var son = metin.LastIndexOf('}');
        if (bas < 0 || son <= bas) return false;
        try
        {
            using var _ = JsonDocument.Parse(metin[bas..(son + 1)], Secenekler);
            return true;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// Ajanın yanıtındaki JSON'u öneriye çevirir; JSON yoksa null. Kodlar listeye oturtulur;
    /// listede olmayan kod önerilirse boş bırakılır ve uyarı eklenir.
    /// </summary>
    public static KokNedenOnerisi? Cozumle(string metin, string kaynak, KodListeleri kodlar)
    {
        var bas = metin.IndexOf('{');
        if (bas < 0) return null;
        var son = metin.LastIndexOf('}');
        var yarim = false;
        JsonDocument? doc = null;
        if (son > bas)
        {
            try { doc = JsonDocument.Parse(metin[bas..(son + 1)], Secenekler); }
            catch (JsonException) { doc = null; }
        }
        if (doc is null)
        {
            // Yanıt yarıda kesildiyse (kapanış parantezleri eksik) tamamlamayı dene
            try { doc = JsonDocument.Parse(Tamamla(metin[bas..]), Secenekler); yarim = true; }
            catch (JsonException) { return null; }
        }

        using (doc)
        {
            var kok = doc.RootElement;
            if (kok.ValueKind != JsonValueKind.Object) return null;
            string? Al(params string[] adlar)
            {
                foreach (var p in kok.EnumerateObject())
                    if (adlar.Any(ad => string.Equals(p.Name, ad, StringComparison.OrdinalIgnoreCase)))
                        return p.Value.ValueKind == JsonValueKind.String ? Temiz(p.Value.GetString(), 1000) : null;
                return null;
            }

            var uyarilar = new List<string>();
            if (yarim) uyarilar.Add("Ajanın yanıtı yarım geldi; son alanlar eksik olabilir.");
            foreach (var p in kok.EnumerateObject())
            {
                if (!string.Equals(p.Name, "uyarilar", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(p.Name, "uyarılar", StringComparison.OrdinalIgnoreCase)) continue;
                if (p.Value.ValueKind == JsonValueKind.Array)
                    uyarilar.AddRange(p.Value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                        .Select(e => Temiz(e.GetString(), 300)).Where(u => u is not null).Select(u => u!));
                else if (p.Value.ValueKind == JsonValueKind.String && Temiz(p.Value.GetString(), 300) is { } tekUyari)
                    uyarilar.Add(tekUyari);
            }

            var kategori = Oturt(Al("kategori", "kokNedenKategorisi"), FiveWhyOnerici.Kategoriler, "Kategori", uyarilar);
            var problemKodu = Oturt(Al("problemKodu", "problem_kodu"), kodlar.Problem, "Problem kodu", uyarilar);
            var nedenKodu = Oturt(Al("nedenKodu", "neden_kodu"), kodlar.Neden, "Neden kodu", uyarilar);
            var aksiyonKodu = Oturt(Al("aksiyonKodu", "aksiyon_kodu"), kodlar.Aksiyon, "Aksiyon kodu", uyarilar);

            var oneri = new KokNedenOnerisi(
                Al("kokNeden", "kok_neden", "kökNeden"),
                kategori, problemKodu, nedenKodu, aksiyonKodu,
                Kisalt(Al("nedenAciklamasi", "neden_aciklamasi", "nedenAçıklaması", "neden"), 250),
                Kisalt(Al("cozum", "çözüm", "cozumAciklamasi"), 250),
                Al("onleyici", "önleyici", "onleyiciFaaliyet"),
                uyarilar.Take(6).ToList(),
                kaynak);

            var bosMu = oneri.KokNeden is null && oneri.Kategori is null && oneri.AksiyonKodu is null
                        && oneri.NedenKodu is null && oneri.ProblemKodu is null && oneri.Onleyici is null
                        && oneri.NedenAciklamasi is null && oneri.Cozum is null;
            return bosMu ? null : oneri;
        }
    }

    /// <summary>
    /// Yarıda kesilmiş JSON'u kapatır: açık metni bitirir, sondaki virgül / iki noktayı temizler,
    /// açık kalan dizi ve nesneleri ters sırayla kapatır.
    /// </summary>
    internal static string Tamamla(string json)
    {
        var yigin = new Stack<char>();
        var metinde = false;
        var kacis = false;
        foreach (var c in json)
        {
            if (metinde)
            {
                if (kacis) kacis = false;
                else if (c == '\\') kacis = true;
                else if (c == '"') metinde = false;
                continue;
            }
            switch (c)
            {
                case '"': metinde = true; break;
                case '{': yigin.Push('}'); break;
                case '[': yigin.Push(']'); break;
                case '}' or ']' when yigin.Count > 0: yigin.Pop(); break;
            }
        }

        var sb = new StringBuilder(json);
        if (kacis) sb.Length--;
        if (metinde) sb.Append('"');
        var sonu = sb.ToString().TrimEnd();
        if (sonu.EndsWith(',')) sonu = sonu[..^1];
        if (sonu.EndsWith(':')) sonu += "null";
        sb.Clear().Append(sonu);
        while (yigin.Count > 0) sb.Append(yigin.Pop());
        return sb.ToString();
    }

    /// <summary>Önerilen değeri listedeki yazılışa oturtur; liste boşsa olduğu gibi bırakır.</summary>
    private static string? Oturt(string? deger, IReadOnlyCollection<string> liste, string ad, List<string> uyarilar)
    {
        if (deger is null || liste.Count == 0) return deger;
        if (KodMetni.Bul(deger, liste) is { } tam) return tam;
        var n = Normal(deger);
        var icinde = liste.Where(x => Normal(x).Contains(n) || n.Contains(Normal(x))).ToList();
        if (icinde.Count == 1) return icinde[0];
        uyarilar.Add($"{ad} listede yok, boş bırakıldı (ajanın önerisi: {deger}).");
        return null;
    }

    private static string Normal(string s) => KodMetni.Normal(s);

    private static readonly JsonDocumentOptions Secenekler = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static void Satir(StringBuilder sb, string ad, string? deger)
    {
        if (!string.IsNullOrWhiteSpace(deger)) sb.AppendLine($"{ad}: {Kisa(deger, 1500)}");
    }

    private static void Liste(StringBuilder sb, string ad, List<string> kodlar)
    {
        sb.AppendLine(kodlar.Count == 0
            ? $"{ad}: (liste yok, bu alanı boş bırak)"
            : $"{ad}: {string.Join("; ", kodlar.Take(150))}");
    }

    private static string? Birlestir(string? ad, string? kod) =>
        string.IsNullOrWhiteSpace(ad) ? kod : string.IsNullOrWhiteSpace(kod) ? ad : $"{ad} ({kod})";

    private static string Kisa(string? s, int n)
    {
        s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length <= n ? s : s[..n] + "…";
    }

    private static string? Kisalt(string? s, int n) => s is null || s.Length <= n ? s : s[..(n - 1)].TrimEnd() + "…";

    private static string? Temiz(string? s, int n)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length <= n ? s : s[..n];
    }
}

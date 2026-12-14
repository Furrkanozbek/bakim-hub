using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BakimHub.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services.Fiix;

public sealed class FiixSettingsModel
{
    [Required(ErrorMessage = "API adresi zorunlu.")]
    [Url(ErrorMessage = "https:// ile başlayan geçerli bir adres girin.")]
    public string BaseUrl { get; set; } = "https://prometeontr1.macmms.com";

    [Required(ErrorMessage = "Application Key zorunlu.")]
    public string AppKey { get; set; } = "";

    [Required(ErrorMessage = "Access Key zorunlu.")]
    public string AccessKey { get; set; } = "";

    /// <summary>Boş bırakılırsa kayıtlı Secret Key korunur.</summary>
    public string? NewSecret { get; set; }

    public bool IsEnabled { get; set; } = true;
}

public sealed record FiixCheck(string Name, bool Ok, string Detail);

/// <summary>Fiix'e yüklenecek dosya (ör. iş emri fotoğrafı).</summary>
public sealed record FiixUploadFile(string FileName, string ContentType, byte[] Content);

public sealed record FiixTestResult(bool Ok, string Summary, IReadOnlyList<FiixCheck> Checks, long ElapsedMs);

/// <summary>Fiix'ten dönen hata (Fiix hatalarda da HTTP 200 döner; yanıttaki "error" nesnesiyle anlaşılır).</summary>
public sealed class FiixApiException(string message, string? code = null) : Exception(message)
{
    public string? Code { get; } = code;
}

/// <summary>
/// Fiix CMMS API istemcisi ve bağlantı ayarları.
/// İstek formatı (resmi "API without SDK" rehberi):
///   POST {BaseUrl}/api/?service=cmms&amp;appKey=..&amp;accessKey=..&amp;signatureMethod=HmacSHA256&amp;signatureVersion=1&amp;timestamp=..
///   Authorization: HMAC-SHA256(secret, URL'nin "https://" sonrası) → küçük harf hex
///   Content-Type: text/plain, gövde JSON
/// </summary>
public sealed class FiixService(
    IDbContextFactory<HubDbContext> dbFactory,
    IDataProtectionProvider dataProtection,
    IHttpClientFactory httpClientFactory,
    ILogger<FiixService> logger)
{
    public const string HttpClientName = "fiix";
    private const string SecretPurpose = "BakimHub.Fiix.Secret.v1";
    private static readonly object ClientVersion = new { major = 2, minor = 8, patch = 1 };

    /// <summary>Bağlantı testinde erişimi kontrol edilen Fiix nesneleri.</summary>
    private static readonly (string ClassName, string Label)[] ProbeClasses =
    {
        ("WorkOrder", "İş emirleri"),
        ("WorkOrderStatus", "İş emri durumları"),
        ("Asset", "Ekipman / lokasyon / parça"),
        ("User", "Kullanıcılar")
    };

    // ---------------- Ayarlar ----------------

    public async Task<FiixConnection?> GetSettingsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.FiixConnections.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync();
    }

    public async Task SaveSettingsAsync(FiixSettingsModel m, string? actor)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var entity = await db.FiixConnections.OrderBy(x => x.Id).FirstOrDefaultAsync();
        if (entity is null)
        {
            entity = new FiixConnection();
            db.FiixConnections.Add(entity);
        }

        entity.BaseUrl = NormalizeBaseUrl(m.BaseUrl);
        entity.AppKey = m.AppKey.Trim();
        entity.AccessKey = m.AccessKey.Trim();
        if (!string.IsNullOrWhiteSpace(m.NewSecret))
            entity.ProtectedSecret = dataProtection.CreateProtector(SecretPurpose).Protect(m.NewSecret.Trim());
        entity.IsEnabled = m.IsEnabled;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = actor;
        await db.SaveChangesAsync();
    }

    // ---------------- Bağlantı testi ----------------

    public async Task<FiixTestResult> TestConnectionAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var checks = new List<FiixCheck>();
        var settings = await GetSettingsAsync();

        if (settings is null || string.IsNullOrEmpty(settings.AppKey) || string.IsNullOrEmpty(settings.ProtectedSecret))
            return await SaveTestAsync(new FiixTestResult(false, "Önce anahtarları kaydedin.", checks, 0));

        // 1) Ping: adres + imza + anahtarlar doğru mu?
        try
        {
            await SendAsync(settings, Rpc("Ping"), ct);
            checks.Add(new FiixCheck("Bağlantı (Ping)", true, $"{settings.BaseUrl} yanıt verdi, imza kabul edildi."));
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            checks.Add(new FiixCheck("Bağlantı (Ping)", false, Describe(ex)));
            return await SaveTestAsync(new FiixTestResult(false, "Fiix'e bağlanılamadı.", checks, sw.ElapsedMilliseconds));
        }

        // 2) Hangi nesnelere erişebiliyoruz?
        foreach (var (className, label) in ProbeClasses)
        {
            try
            {
                using var doc = await SendAsync(settings, Find(className, "id", maxObjects: 1), ct);
                var total = doc.RootElement.TryGetProperty("totalObjects", out var t) && t.TryGetInt64(out var n) ? n : (long?)null;
                checks.Add(new FiixCheck($"{label} ({className})", true,
                    total is null ? "Erişilebilir." : $"Erişilebilir · toplam {total:N0} kayıt"));
            }
            catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
            {
                checks.Add(new FiixCheck($"{label} ({className})", false, Describe(ex)));
            }
        }

        var ok = checks.All(c => c.Ok);
        var summary = ok
            ? "Bağlantı başarılı; tüm temel nesnelere erişiliyor."
            : "Bağlantı kuruldu, ancak bazı nesnelere erişilemiyor (API kullanıcısının yetkilerini kontrol edin).";
        return await SaveTestAsync(new FiixTestResult(ok, summary, checks, sw.ElapsedMilliseconds));
    }

    // ---------------- Yazma yetkisi testi ----------------

    /// <summary>
    /// Verilen koddaki iş emrinin açıklamasını okuyup AYNI değeri geri yazar (ChangeRequest).
    /// Veri değişmez; Fiix yazma yetkisi yoksa isteği reddeder. Fiix "son güncelleme" bilgisini yenileyebilir.
    /// </summary>
    public async Task<FiixTestResult> TestWriteAccessAsync(string workOrderCode, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var checks = new List<FiixCheck>();
        var settings = await GetSettingsAsync();
        if (settings is null || string.IsNullOrEmpty(settings.ProtectedSecret))
            return new FiixTestResult(false, "Önce anahtarları kaydedin.", checks, 0);

        var code = workOrderCode.Trim();
        long id;
        string? description;
        try
        {
            var filters = new object[] { new { ql = "strCode = ?", parameters = new object[] { code } } };
            using var doc = await SendAsync(settings, Find("WorkOrder", "id, strCode, strDescription", maxObjects: 1, filters: filters), ct);
            if (!doc.RootElement.TryGetProperty("objects", out var objs) || objs.ValueKind != JsonValueKind.Array || objs.GetArrayLength() == 0)
            {
                checks.Add(new FiixCheck("İş emrini bul", false, $"\"{code}\" kodlu iş emri bulunamadı."));
                return new FiixTestResult(false, "Test edilecek iş emri bulunamadı.", checks, sw.ElapsedMilliseconds);
            }
            var wo = objs[0];
            id = wo.GetProperty("id").GetInt64();
            description = wo.TryGetProperty("strDescription", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            checks.Add(new FiixCheck("İş emrini bul", true, $"{code} bulundu (id {id})."));
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            checks.Add(new FiixCheck("İş emrini bul", false, Describe(ex)));
            return new FiixTestResult(false, "İş emri okunamadı.", checks, sw.ElapsedMilliseconds);
        }

        try
        {
            var obj = new Dictionary<string, object?>
            {
                ["id"] = id,
                ["className"] = "WorkOrder",
                ["strDescription"] = description
            };
            using var _ = await SendAsync(settings, Change("WorkOrder", "strDescription", obj), ct);
            checks.Add(new FiixCheck("Güncelleme (aynı değer)", true, "Fiix güncelleme isteğini kabul etti; veri değişmedi."));
            return new FiixTestResult(true, "Yazma yetkisi VAR: Hub iş emirlerini güncelleyebilir.", checks, sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            checks.Add(new FiixCheck("Güncelleme (aynı değer)", false, Describe(ex)));
            return new FiixTestResult(false,
                "Yazma yetkisi YOK veya güncelleme reddedildi (anahtarı oluşturan kullanıcının Fiix yetkilerini kontrol edin).",
                checks, sw.ElapsedMilliseconds);
        }
    }

    // ---------------- Düşük seviye istemci ----------------

    public static object Rpc(string name) => new { _maCn = "RpcRequest", clientVersion = ClientVersion, name, action = name };

    public static object Find(string className, string fields, int? maxObjects = null, object[]? filters = null,
        string? orderBy = null, int? startIndex = null)
        => new { _maCn = "FindRequest", clientVersion = ClientVersion, className, fields, filters, orderBy, startIndex, maxObjects };

    /// <summary>Sayfalayarak (startIndex) tüm eşleşen kayıtları getirir.</summary>
    public async Task<List<JsonElement>> FindAllAsync(FiixConnection settings, string className, string fields,
        object[]? filters = null, int pageSize = 1000, int maxTotal = 20000, CancellationToken ct = default)
    {
        var result = new List<JsonElement>();
        var start = 0;
        while (result.Count < maxTotal)
        {
            using var doc = await SendAsync(settings, Find(className, fields, pageSize, filters, null, start == 0 ? null : start), ct);
            var root = doc.RootElement;
            var page = root.TryGetProperty("objects", out var objs) && objs.ValueKind == JsonValueKind.Array
                ? objs.EnumerateArray().Select(o => o.Clone()).ToList()
                : new List<JsonElement>();
            result.AddRange(page);
            var total = root.TryGetProperty("totalObjects", out var t) && t.TryGetInt32(out var n) ? n : (int?)null;
            if (page.Count < pageSize || (total is not null && result.Count >= total)) break;
            start += page.Count;
        }
        return result;
    }

    /// <summary>
    /// Önce tüm alanlarla dener; Fiix bir alanı tanımazsa zorunlu alanlarla tekrar dener ve isteğe bağlı
    /// alanları tek tek deneyerek bu kiracıda hangilerinin desteklendiğini bulur.
    /// </summary>
    public async Task<(List<JsonElement> Items, HashSet<string> Supported, List<string> Unsupported)> FindAllWithFallbackAsync(
        FiixConnection settings, string className, string[] required, string[] optional, object[]? filters = null,
        int maxTotal = 20000, CancellationToken ct = default)
    {
        try
        {
            var all = required.Concat(optional).ToArray();
            var items = await FindAllAsync(settings, className, string.Join(", ", all), filters, maxTotal: maxTotal, ct: ct);
            return (items, all.ToHashSet(), new List<string>());
        }
        catch (FiixApiException) when (optional.Length > 0)
        {
            // aşağıda alan alan denenecek
        }

        var supported = required.ToHashSet();
        var unsupported = new List<string>();
        foreach (var field in optional)
        {
            try
            {
                using var _ = await SendAsync(settings, Find(className, string.Join(", ", required.Append(field)), 1, filters), ct);
                supported.Add(field);
            }
            catch (FiixApiException)
            {
                unsupported.Add(field);
            }
        }
        var list = await FindAllAsync(settings, className, string.Join(", ", supported), filters, maxTotal: maxTotal, ct: ct);
        return (list, supported, unsupported);
    }

    public static object Change(string className, string changeFields, object obj, string fields = "id")
        => new { _maCn = "ChangeRequest", clientVersion = ClientVersion, className, fields, changeFields, @object = obj };

    /// <summary>Yeni kayıt (AddRequest). <paramref name="obj"/> içinde "className" de bulunmalıdır.</summary>
    public static object Add(string className, object obj, string fields = "id")
        => new { _maCn = "AddRequest", clientVersion = ClientVersion, className, fields, @object = obj };

    /// <summary>İmzalı istek gönderir, Fiix "error" döndürürse FiixApiException fırlatır.</summary>
    public async Task<JsonDocument> SendAsync(FiixConnection settings, object body, CancellationToken ct = default)
    {
        var (url, signature) = SignedUrl(settings, "/api/", "service=cmms");

        var json = JsonSerializer.Serialize(body, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "text/plain")
        };
        request.Headers.TryAddWithoutValidation("Authorization", signature);

        var http = httpClientFactory.CreateClient(HttpClientName);
        using var response = await http.SendAsync(request, ct);
        return await ReadResponseAsync(response, ct);
    }

    /// <summary>
    /// Dosyaları Fiix'e yükler ve bir kayda bağlar (iş emri için <c>WORK_ORDER_INFO</c> + iş emri id'si → iş emrinin "Dosyalar" sekmesi).
    /// Biçim resmi Fiix JS istemcisindeki <c>uploadFile</c> ile aynıdır:
    ///   POST {BaseUrl}/api/upload?action=uploadFile&amp;service=cmms&amp;appKey=..&amp;accessKey=..&amp;timestamp=..&amp;signature… (aynı HMAC imzası)
    ///   multipart/form-data: "descriptions" = JSON [{sourceInfo, sourceIdString, fieldName}], her dosya fieldName adlı parçada.
    /// </summary>
    public async Task<JsonDocument> UploadFilesAsync(FiixConnection settings, string sourceInfo, long sourceId,
        IReadOnlyList<FiixUploadFile> files, CancellationToken ct = default)
    {
        if (files.Count == 0) throw new ArgumentException("Yüklenecek dosya yok.", nameof(files));

        var (url, signature) = SignedUrl(settings, "/api/upload", "action=uploadFile&service=cmms");

        var descriptions = files.Select((_, i) => new
        {
            sourceInfo,
            sourceIdString = sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            fieldName = $"file{i + 1}"
        }).ToArray();

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(descriptions), Encoding.UTF8), "descriptions");
        for (var i = 0; i < files.Count; i++)
        {
            var part = new ByteArrayContent(files[i].Content);
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(files[i].ContentType);
            form.Add(part, $"file{i + 1}", files[i].FileName);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        request.Headers.TryAddWithoutValidation("Authorization", signature);

        var http = httpClientFactory.CreateClient(UploadHttpClientName);
        using var response = await http.SendAsync(request, ct);
        return await ReadResponseAsync(response, ct);
    }

    /// <summary>Dosya yüklemeleri için daha uzun zaman aşımlı HTTP istemcisi.</summary>
    public const string UploadHttpClientName = "fiix-upload";

    /// <summary>İmzalı Fiix adresi: {BaseUrl}{path}?{önEk}&amp;appKey..&amp;accessKey..&amp;signatureMethod..&amp;timestamp.. ve imzası.</summary>
    private (string Url, string Signature) SignedUrl(FiixConnection settings, string path, string prefixQuery)
    {
        var secret = dataProtection.CreateProtector(SecretPurpose).Unprotect(settings.ProtectedSecret!);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var url = $"{NormalizeBaseUrl(settings.BaseUrl)}{path}?{prefixQuery}" +
                  $"&appKey={Uri.EscapeDataString(settings.AppKey)}" +
                  $"&accessKey={Uri.EscapeDataString(settings.AccessKey)}" +
                  "&signatureMethod=HmacSHA256&signatureVersion=1" +
                  $"&timestamp={timestamp}";
        return (url, Sign(url, secret));
    }

    private static async Task<JsonDocument> ReadResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            var location = response.Headers.Location?.ToString() ?? "?";
            throw new FiixApiException(
                $"API adresi başka bir adrese yönlendiriyor ({(int)response.StatusCode} → {location}). " +
                "\"API adresi\" alanını yönlendirilen sunucu adresiyle değiştirip tekrar deneyin.", "REDIRECT");
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
            throw new FiixApiException($"Fiix isteği reddetti (HTTP {(int)response.StatusCode}). Anahtarları kontrol edin.", "AUTH");
        if (!response.IsSuccessStatusCode)
            throw new FiixApiException($"Fiix HTTP {(int)response.StatusCode} döndürdü.", "HTTP");

        var text = await response.Content.ReadAsStringAsync(ct);
        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith('{'))
            throw new FiixApiException(
                "Yanıt JSON değil (muhtemelen bir web sayfası döndü). API adresi yanlış olabilir.", "NOT_JSON");

        var doc = JsonDocument.Parse(text);
        if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
        {
            var msg = err.TryGetProperty("message", out var m) ? m.GetString() : null;
            var code = err.TryGetProperty("code", out var c) ? c.ToString() : null;
            doc.Dispose();
            throw new FiixApiException(string.IsNullOrWhiteSpace(msg) ? "Fiix bir hata döndürdü." : msg!, code);
        }
        return doc;
    }

    /// <summary>HMAC-SHA256(secret, protokolsüz URL) → küçük harf hex.</summary>
    public static string Sign(string url, string secret)
    {
        var withoutProtocol = url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(withoutProtocol));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string NormalizeBaseUrl(string url)
    {
        var u = url.Trim().TrimEnd('/');
        if (u.EndsWith("/api", StringComparison.OrdinalIgnoreCase)) u = u[..^4];
        return u;
    }

    private static string Describe(Exception ex) => ex switch
    {
        FiixApiException f => f.Code is null ? f.Message : $"{f.Message} (kod: {f.Code})",
        TaskCanceledException => "Zaman aşımı: Fiix 20 saniyede yanıt vermedi (ağ/proxy engeli olabilir).",
        HttpRequestException h => $"Ağ hatası: {h.Message}",
        JsonException => "Yanıt çözümlenemedi (beklenmeyen format).",
        _ => ex.Message
    };

    private async Task<FiixTestResult> SaveTestAsync(FiixTestResult result)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var entity = await db.FiixConnections.OrderBy(x => x.Id).FirstOrDefaultAsync();
            if (entity is not null)
            {
                entity.LastTestAt = DateTime.UtcNow;
                entity.LastTestOk = result.Ok;
                var lines = result.Checks.Select(c => $"{(c.Ok ? "Tamam" : "Sorun")} · {c.Name}: {c.Detail}");
                var text = result.Summary + Environment.NewLine + string.Join(Environment.NewLine, lines);
                entity.LastTestSummary = text.Length > 2000 ? text[..2000] : text;
                await db.SaveChangesAsync();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fiix test sonucu kaydedilemedi.");
        }
        return result;
    }
}

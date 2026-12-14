using System.Globalization;
using System.Text.Json;

namespace BakimHub.Web.Services.Fiix;

public sealed record FiixStatus(long Id, string Name, int? ControlId);

public sealed record FiixUser(long Id, string Name);

public sealed class FiixWorkOrder
{
    public long Id { get; init; }
    public string Code { get; init; } = "";
    public string? Description { get; init; }
    public long? StatusId { get; init; }
    public string? Assets { get; init; }
    public string? AssignedUsers { get; init; }
    public string? CreatedText { get; init; }
    public string? DueText { get; init; }
    public string? CompletedText { get; init; }
    public string? CompletionNotes { get; init; }
    public long? CompletedByUserId { get; init; }

    /// <summary>Fiix'in tarih alanlarını hangi biçimde döndürdüğü (Number = epoch ms, String = metin).</summary>
    public JsonValueKind DateKind { get; init; } = JsonValueKind.Undefined;
    public string? DateSample { get; init; }

    /// <summary>Bu Fiix kiracısında okunabildiği doğrulanan alanlar.</summary>
    public IReadOnlySet<string> Supported { get; init; } = new HashSet<string>();
    public IReadOnlyList<string> Unsupported { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Fiix iş emri okuma / kapatma. Fiix API alan adları resmi belgede tam listelenmediği için
/// isteğe bağlı alanlar "dene, desteklenmiyorsa çıkar" yöntemiyle doğrulanır ve ekranda raporlanır.
/// </summary>
public sealed class FiixWorkOrderService(FiixService fiix)
{
    private static readonly string[] WoRequired = { "id", "strCode", "strDescription" };
    private static readonly string[] WoOptional =
    {
        "intWorkOrderStatusID", "strAssets", "strAssignedUsers", "dtmDateCreated",
        "dtmSuggestedCompletionDate", "dtmDateCompleted", "strCompletionNotes", "intCompletedByUserID"
    };

    public async Task<List<FiixStatus>> GetStatusesAsync(CancellationToken ct = default)
    {
        var s = await RequireSettingsAsync();
        var (items, supported, _) = await FindWithFallbackAsync(s, "WorkOrderStatus",
            new[] { "id", "strName" }, new[] { "intControlID" }, null, 200, ct);
        return items.Select(e => new FiixStatus(
                GetLong(e, "id") ?? 0,
                GetString(e, "strName") ?? "?",
                supported.Contains("intControlID") ? (int?)GetLong(e, "intControlID") : null))
            .OrderBy(x => x.Name)
            .ToList();
    }

    public async Task<List<FiixUser>> GetUsersAsync(CancellationToken ct = default)
    {
        var s = await RequireSettingsAsync();
        var (items, supported, _) = await FindWithFallbackAsync(s, "User",
            new[] { "id" }, new[] { "strFullName", "strUserName" }, null, 1000, ct);
        return items.Select(e => new FiixUser(
                GetLong(e, "id") ?? 0,
                GetString(e, "strFullName") ?? GetString(e, "strUserName") ?? $"#{GetLong(e, "id")}"))
            .Where(u => u.Id != 0)
            .OrderBy(u => u.Name, StringComparer.Create(new CultureInfo("tr-TR"), true))
            .ToList();
    }

    public async Task<FiixWorkOrder?> GetByCodeAsync(string code, CancellationToken ct = default)
    {
        var s = await RequireSettingsAsync();
        var filters = new object[] { new { ql = "strCode = ?", parameters = new object[] { code.Trim() } } };
        var (items, supported, unsupported) = await FindWithFallbackAsync(s, "WorkOrder", WoRequired, WoOptional, filters, 1, ct);
        if (items.Count == 0) return null;

        var e = items[0];
        var dateEl = FirstPresent(e, "dtmDateCreated", "dtmSuggestedCompletionDate", "dtmDateCompleted");
        return new FiixWorkOrder
        {
            Id = GetLong(e, "id") ?? 0,
            Code = GetString(e, "strCode") ?? code,
            Description = GetString(e, "strDescription"),
            StatusId = GetLong(e, "intWorkOrderStatusID"),
            Assets = GetString(e, "strAssets"),
            AssignedUsers = GetString(e, "strAssignedUsers"),
            CreatedText = DateText(e, "dtmDateCreated"),
            DueText = DateText(e, "dtmSuggestedCompletionDate"),
            CompletedText = DateText(e, "dtmDateCompleted"),
            CompletionNotes = GetString(e, "strCompletionNotes"),
            CompletedByUserId = GetLong(e, "intCompletedByUserID"),
            DateKind = dateEl?.ValueKind ?? JsonValueKind.Undefined,
            DateSample = dateEl?.ToString(),
            Supported = supported,
            Unsupported = unsupported
        };
    }

    /// <summary>
    /// İş emrinin durumunu ve (destekleniyorsa) tamamlama bilgilerini günceller. Gönderilen alanların listesini döner.
    /// </summary>
    public async Task<List<string>> CompleteAsync(FiixWorkOrder wo, long statusId, string? notes,
        long? completedByUserId, DateTime? completedAtLocal, CancellationToken ct = default)
    {
        if (!wo.Supported.Contains("intWorkOrderStatusID"))
            throw new FiixApiException("Bu Fiix'te iş emri durum alanı (intWorkOrderStatusID) API'den okunamıyor; kapatma yapılamaz.");

        var s = await RequireSettingsAsync();
        var obj = new Dictionary<string, object?>
        {
            ["id"] = wo.Id,
            ["className"] = "WorkOrder",
            ["intWorkOrderStatusID"] = statusId
        };
        var changed = new List<string> { "intWorkOrderStatusID" };

        if (!string.IsNullOrWhiteSpace(notes) && wo.Supported.Contains("strCompletionNotes"))
        {
            obj["strCompletionNotes"] = notes.Trim();
            changed.Add("strCompletionNotes");
        }
        if (completedByUserId is not null && wo.Supported.Contains("intCompletedByUserID"))
        {
            obj["intCompletedByUserID"] = completedByUserId;
            changed.Add("intCompletedByUserID");
        }
        if (completedAtLocal is not null && wo.Supported.Contains("dtmDateCompleted"))
        {
            obj["dtmDateCompleted"] = FormatDate(completedAtLocal.Value, wo.DateKind, wo.DateSample);
            changed.Add("dtmDateCompleted");
        }

        using var _ = await fiix.SendAsync(s, FiixService.Change("WorkOrder", string.Join(",", changed), obj), ct);
        return changed;
    }

    // ---------------- yardımcılar ----------------

    private async Task<BakimHub.Web.Data.FiixConnection> RequireSettingsAsync()
    {
        var s = await fiix.GetSettingsAsync();
        if (s is null || string.IsNullOrEmpty(s.ProtectedSecret))
            throw new FiixApiException("Fiix bağlantısı tanımlı değil (Yönetim → Fiix bağlantısı).");
        if (!s.IsEnabled)
            throw new FiixApiException("Fiix entegrasyonu kapalı (Yönetim → Fiix bağlantısı).");
        return s;
    }

    /// <summary>
    /// Önce tüm alanlarla dener; Fiix hata verirse zorunlu alanlarla dener ve isteğe bağlı alanları
    /// tek tek ekleyerek hangilerinin desteklendiğini bulur.
    /// </summary>
    private async Task<(List<JsonElement> Items, HashSet<string> Supported, List<string> Unsupported)> FindWithFallbackAsync(
        BakimHub.Web.Data.FiixConnection s, string className, string[] required, string[] optional,
        object[]? filters, int maxObjects, CancellationToken ct)
    {
        try
        {
            var all = required.Concat(optional).ToArray();
            var items = await FindAsync(s, className, all, filters, maxObjects, ct);
            return (items, all.ToHashSet(), new List<string>());
        }
        catch (FiixApiException) when (optional.Length > 0)
        {
            // zorunlu alanlarla tekrar dene (bu da hata verirse yukarı fırlar)
        }

        var baseItems = await FindAsync(s, className, required, filters, maxObjects, ct);
        var supported = required.ToHashSet();
        var unsupported = new List<string>();
        foreach (var field in optional)
        {
            try
            {
                await FindAsync(s, className, required.Append(field).ToArray(), filters, 1, ct);
                supported.Add(field);
            }
            catch (FiixApiException)
            {
                unsupported.Add(field);
            }
        }

        var finalItems = supported.Count == required.Length
            ? baseItems
            : await FindAsync(s, className, supported.ToArray(), filters, maxObjects, ct);
        return (finalItems, supported, unsupported);
    }

    private async Task<List<JsonElement>> FindAsync(BakimHub.Web.Data.FiixConnection s, string className,
        string[] fields, object[]? filters, int maxObjects, CancellationToken ct)
    {
        using var doc = await fiix.SendAsync(s, FiixService.Find(className, string.Join(", ", fields), maxObjects, filters), ct);
        if (!doc.RootElement.TryGetProperty("objects", out var objs) || objs.ValueKind != JsonValueKind.Array)
            return new List<JsonElement>();
        return objs.EnumerateArray().Select(o => o.Clone()).ToList();
    }

    private static JsonElement? FirstPresent(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            if (e.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                return v;
        return null;
    }

    private static string? GetString(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? GetLong(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var m)) return m;
        return null;
    }

    private static string? DateText(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var ms) && ms > 0)
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        if (v.ValueKind == JsonValueKind.String)
        {
            var str = v.GetString();
            return DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d.ToString("dd.MM.yyyy HH:mm") : str;
        }
        return null;
    }

    /// <summary>Tarihi, Fiix'in okumada kullandığı biçimin aynısıyla gönderir.</summary>
    private static object FormatDate(DateTime local, JsonValueKind kind, string? sample)
    {
        if (kind == JsonValueKind.String)
            return sample is not null && sample.Contains('T')
                ? local.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)
                : local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)).ToUnixTimeMilliseconds();
    }
}

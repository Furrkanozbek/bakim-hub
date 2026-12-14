using System.Text.Json;

namespace BakimHub.Web.Services.Fiix;

/// <summary>
/// Fiix yanıt nesnelerinden alan okuma. "dv_" ile başlayan görüntü değerleri Fiix'te nesnenin
/// "extraFields" haritasında döner; bu yardımcılar her iki yere de bakar.
/// </summary>
public static class FiixJson
{
    public static bool TryGet(JsonElement e, string name, out JsonElement value)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty(name, out value)) return true;
            if (e.TryGetProperty("extraFields", out var extra) && extra.ValueKind == JsonValueKind.Object
                && extra.TryGetProperty(name, out value)) return true;
        }
        value = default;
        return false;
    }

    public static string? Str(JsonElement e, string name)
    {
        if (!TryGet(e, name, out var v)) return null;
        var s = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null
        };
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    public static long? Long(JsonElement e, string name)
    {
        if (!TryGet(e, name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var m)) return m;
        return null;
    }

    /// <summary>Fiix zaman damgası (epoch ms) → yerel saat.</summary>
    public static DateTime? Date(JsonElement e, string name)
    {
        var ms = Long(e, name);
        return ms is > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms.Value).LocalDateTime : null;
    }

    /// <summary>
    /// Fiix filtre (ql) parametresi için tarih: "dtm…" alanları UTC saatinde ISO metni ister
    /// (ör. "2021-05-27T09:45:37"); epoch ms yalnızca "int…" alanlarında geçerlidir.
    /// </summary>
    public static string ToFiltreTarihi(DateTime local)
        => DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime()
            .ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public static long ToEpochMs(DateTime local)
        => new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)).ToUnixTimeMilliseconds();
}

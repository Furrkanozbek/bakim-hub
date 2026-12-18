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

    /// <summary>
    /// Fiix zaman damgası → yerel saat. Çoğu sınıf epoch ms (sayı) döndürür; bazıları (ör. AssetOfflineTracker)
    /// metin döndürebilir: "2026-12-17 08:41:00" gibi saat dilimi olmayan metinler, filtrelerde olduğu gibi UTC kabul edilir.
    /// </summary>
    public static DateTime? Date(JsonElement e, string name)
    {
        if (!TryGet(e, name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetInt64(out var n) && n > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(n).LocalDateTime : null;
        if (v.ValueKind != JsonValueKind.String) return null;

        var s = v.GetString()?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (long.TryParse(s, out var ms))
            return ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : null;
        return DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
                   System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
            ? t.LocalDateTime
            : null;
    }

    /// <summary>Tanı için alanın ham değeri (ör. "2026-12-17 08:41:00" ya da "1797..."); yoksa "yok".</summary>
    public static string Ham(JsonElement e, string name)
        => TryGet(e, name, out var v) ? (v.ValueKind == JsonValueKind.Null ? "null" : v.GetRawText()) : "yok";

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

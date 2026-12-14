namespace BakimHub.Web.Services;

/// <summary>
/// Uygulama/yetki listesi değiştiğinde açık olan tüm oturumların sol menüsünü yenilemek için
/// basit, uygulama genelinde (singleton) olay yayını.
/// </summary>
public sealed class HubEvents
{
    public event Func<Task>? AppsChanged;

    public async Task RaiseAppsChangedAsync()
    {
        var handlers = AppsChanged;
        if (handlers is null) return;
        foreach (var h in handlers.GetInvocationList().Cast<Func<Task>>())
        {
            try { await h(); } catch { /* kopmuş devre (circuit) olabilir; yok say */ }
        }
    }
}

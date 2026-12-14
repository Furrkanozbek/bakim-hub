namespace BakimHub.Web.Services;

public sealed class OpenApp
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public required string Icon { get; init; }
    /// <summary>Artırıldığında iframe yeniden yüklenir.</summary>
    public int Version { get; set; }
    public string FrameSrc => $"launch/{Id}?v={Version}";
}

/// <summary>
/// Kullanıcının oturumu (Blazor devresi) boyunca açık tuttuğu uygulamalar.
/// Açılan her uygulama kendi iframe'inde canlı kalır; sekmeler arası geçişte yeniden yüklenmez.
/// </summary>
public sealed class WorkspaceState
{
    private readonly List<OpenApp> _open = new();

    public IReadOnlyList<OpenApp> OpenApps => _open;
    public int? ActiveAppId { get; private set; }
    public event Action? Changed;

    public void Open(int id, string name, string icon)
    {
        if (_open.All(a => a.Id != id))
            _open.Add(new OpenApp { Id = id, Name = name, Icon = icon });
        ActiveAppId = id;
        Changed?.Invoke();
    }

    public void Close(int id)
    {
        _open.RemoveAll(a => a.Id == id);
        if (ActiveAppId == id) ActiveAppId = null;
        Changed?.Invoke();
    }

    public void Reload(int id)
    {
        var app = _open.FirstOrDefault(a => a.Id == id);
        if (app is null) return;
        app.Version++;
        Changed?.Invoke();
    }

    public void Deactivate()
    {
        if (ActiveAppId is null) return;
        ActiveAppId = null;
        Changed?.Invoke();
    }

    /// <summary>Yetkisi kaldırılan uygulamaları kapatır.</summary>
    public void Retain(IEnumerable<int> allowedIds)
    {
        var allowed = allowedIds.ToHashSet();
        if (_open.RemoveAll(a => !allowed.Contains(a.Id)) == 0) return;
        if (ActiveAppId is int id && !allowed.Contains(id)) ActiveAppId = null;
        Changed?.Invoke();
    }
}

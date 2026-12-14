using MudBlazor;

namespace BakimHub.Web.Services;

/// <summary>Admin panelinde uygulamalara atanabilecek ikonlar (DB'de anahtar adı saklanır).</summary>
public static class IconCatalog
{
    public static readonly IReadOnlyDictionary<string, string> Icons = new Dictionary<string, string>
    {
        ["Apps"] = MudBlazor.Icons.Material.Outlined.Apps,
        ["Build"] = MudBlazor.Icons.Material.Outlined.Build,
        ["Speed"] = MudBlazor.Icons.Material.Outlined.Speed,
        ["ReportProblem"] = MudBlazor.Icons.Material.Outlined.ReportProblem,
        ["Analytics"] = MudBlazor.Icons.Material.Outlined.Analytics,
        ["Engineering"] = MudBlazor.Icons.Material.Outlined.Engineering,
        ["PrecisionManufacturing"] = MudBlazor.Icons.Material.Outlined.PrecisionManufacturing,
        ["Handyman"] = MudBlazor.Icons.Material.Outlined.Handyman,
        ["Construction"] = MudBlazor.Icons.Material.Outlined.Construction,
        ["Factory"] = MudBlazor.Icons.Material.Outlined.Factory,
        ["Settings"] = MudBlazor.Icons.Material.Outlined.Settings,
        ["Assignment"] = MudBlazor.Icons.Material.Outlined.Assignment,
        ["FactCheck"] = MudBlazor.Icons.Material.Outlined.FactCheck,
        ["Inventory"] = MudBlazor.Icons.Material.Outlined.Inventory,
        ["Bolt"] = MudBlazor.Icons.Material.Outlined.Bolt,
        ["Thermostat"] = MudBlazor.Icons.Material.Outlined.Thermostat,
        ["Science"] = MudBlazor.Icons.Material.Outlined.Science,
        ["BugReport"] = MudBlazor.Icons.Material.Outlined.BugReport,
        ["Dashboard"] = MudBlazor.Icons.Material.Outlined.Dashboard,
        ["Timeline"] = MudBlazor.Icons.Material.Outlined.Timeline,
        ["Storage"] = MudBlazor.Icons.Material.Outlined.Storage,
        ["Link"] = MudBlazor.Icons.Material.Outlined.Link,
        ["Air"] = MudBlazor.Icons.Material.Outlined.Air,
        ["QrCode"] = MudBlazor.Icons.Material.Outlined.QrCode2
    };

    public static string Get(string? key)
        => key is not null && Icons.TryGetValue(key, out var svg) ? svg : MudBlazor.Icons.Material.Outlined.Apps;
}

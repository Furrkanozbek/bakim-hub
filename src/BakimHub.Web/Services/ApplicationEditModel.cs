using System.ComponentModel.DataAnnotations;
using BakimHub.Web.Data;

namespace BakimHub.Web.Services;

public sealed class ApplicationEditModel
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Uygulama adı zorunlu.")]
    [MaxLength(100)]
    public string Name { get; set; } = "";

    [Required(ErrorMessage = "URL zorunlu.")]
    [RegularExpression(@"^(https?://\S+|/\S*)$",
        ErrorMessage = "http(s):// ile başlayan bir adres ya da Hub modülü için / ile başlayan yol (ör. /by) girin.")]
    [MaxLength(500)]
    public string Url { get; set; } = "https://";

    [MaxLength(500)]
    public string? Description { get; set; }

    public string Icon { get; set; } = "Apps";

    public IntegrationType IntegrationType { get; set; } = IntegrationType.DirectLink;

    public OpenMode OpenMode { get; set; } = OpenMode.Embedded;

    [Range(0, 9999)]
    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    public static ApplicationEditModel From(HubApplication a) => new()
    {
        Id = a.Id, Name = a.Name, Url = a.Url, Description = a.Description, Icon = a.Icon,
        IntegrationType = a.IntegrationType, OpenMode = a.OpenMode, SortOrder = a.SortOrder, IsActive = a.IsActive
    };

    public HubApplication ToEntity() => new()
    {
        Id = Id, Name = Name, Url = Url, Description = Description, Icon = Icon,
        IntegrationType = IntegrationType, OpenMode = OpenMode, SortOrder = SortOrder, IsActive = IsActive
    };
}

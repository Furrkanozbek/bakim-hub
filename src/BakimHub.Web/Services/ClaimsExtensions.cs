using System.Security.Claims;

namespace BakimHub.Web.Services;

public static class ClaimsExtensions
{
    public const string FullNameClaim = "full_name";

    public static string? GetUserId(this ClaimsPrincipal user)
        => user.FindFirstValue(ClaimTypes.NameIdentifier);

    public static string GetDisplayName(this ClaimsPrincipal user)
    {
        var full = user.FindFirstValue(FullNameClaim);
        return string.IsNullOrWhiteSpace(full) ? user.Identity?.Name ?? "" : full;
    }

    public static string GetInitials(this ClaimsPrincipal user)
    {
        var parts = user.GetDisplayName().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant()
        };
    }
}

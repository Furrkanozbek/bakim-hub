using System.Security.Claims;
using BakimHub.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace BakimHub.Web.Services;

/// <summary>Oturum cookie'sine kullanıcının adını soyadını ekler (üst bar için).</summary>
public sealed class HubClaimsPrincipalFactory(
    UserManager<AppUser> userManager,
    RoleManager<IdentityRole> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser, IdentityRole>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        if (!string.IsNullOrWhiteSpace(user.FullName))
            identity.AddClaim(new Claim(ClaimsExtensions.FullNameClaim, user.FullName));
        return identity;
    }
}

using System.ComponentModel.DataAnnotations;
using BakimHub.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services;

public sealed class UserListItem
{
    public string Id { get; init; } = "";
    public string UserName { get; init; } = "";
    public string FullName { get; init; } = "";
    public string? Email { get; init; }
    public string? Department { get; init; }
    public bool IsActive { get; init; }
    public bool IsAdmin { get; init; }
    public DateTime? LastLoginAt { get; init; }
    public int AppCount { get; init; }
}

public sealed class UserEditModel
{
    public string? Id { get; set; }

    [Required(ErrorMessage = "Kullanıcı adı zorunlu.")]
    [RegularExpression(@"^[a-zA-Z0-9._\-@]{3,50}$", ErrorMessage = "3-50 karakter; harf, rakam ve . _ - @ kullanılabilir.")]
    public string UserName { get; set; } = "";

    [Required(ErrorMessage = "Ad soyad zorunlu.")]
    [MaxLength(150)]
    public string FullName { get; set; } = "";

    [EmailAddress(ErrorMessage = "Geçerli bir e-posta girin.")]
    public string? Email { get; set; }

    [MaxLength(100)]
    public string? Department { get; set; }

    /// <summary>Sadece yeni kullanıcıda zorunlu.</summary>
    public string? Password { get; set; }

    public bool IsAdmin { get; set; }

    public bool IsActive { get; set; } = true;
}

/// <summary>
/// Kullanıcı yönetimi. Blazor Server devresinde uzun yaşayan UserManager/DbContext sorunlarını önlemek için
/// her işlem kendi DI scope'unda çalışır.
/// </summary>
public sealed class UserAdminService(IServiceScopeFactory scopeFactory, HubEvents events)
{
    public async Task<List<UserListItem>> GetUsersAsync()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();

        var adminIds = await (from ur in db.UserRoles
                              join r in db.Roles on ur.RoleId equals r.Id
                              where r.Name == Roles.Admin
                              select ur.UserId).ToListAsync();
        var adminSet = adminIds.ToHashSet();

        var users = await db.Users.AsNoTracking()
            .OrderBy(u => u.FullName)
            .Select(u => new
            {
                u.Id, u.UserName, u.FullName, u.Email, u.Department, u.IsActive, u.LastLoginAt,
                AppCount = u.AppMappings.Count(m => m.IsEnabled)
            }).ToListAsync();

        return users.Select(u => new UserListItem
        {
            Id = u.Id, UserName = u.UserName ?? "", FullName = u.FullName, Email = u.Email,
            Department = u.Department, IsActive = u.IsActive, LastLoginAt = u.LastLoginAt,
            AppCount = u.AppCount, IsAdmin = adminSet.Contains(u.Id)
        }).ToList();
    }

    public async Task<UserListItem?> GetUserAsync(string id)
        => (await GetUsersAsync()).FirstOrDefault(u => u.Id == id);

    public async Task<IdentityResult> CreateAsync(UserEditModel m)
    {
        if (string.IsNullOrWhiteSpace(m.Password))
            return IdentityResult.Failed(new IdentityError { Description = "Yeni kullanıcı için şifre zorunlu." });

        await using var scope = scopeFactory.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        var user = new AppUser
        {
            UserName = m.UserName.Trim(),
            FullName = m.FullName.Trim(),
            Email = string.IsNullOrWhiteSpace(m.Email) ? null : m.Email.Trim(),
            Department = m.Department?.Trim(),
            IsActive = m.IsActive,
            EmailConfirmed = true
        };

        var result = await um.CreateAsync(user, m.Password);
        if (!result.Succeeded) return result;

        var roles = m.IsAdmin ? new[] { Roles.User, Roles.Admin } : new[] { Roles.User };
        result = await um.AddToRolesAsync(user, roles);
        if (result.Succeeded) m.Id = user.Id;
        return result;
    }

    public async Task<IdentityResult> UpdateAsync(UserEditModel m, string actingUserId)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        var user = await um.FindByIdAsync(m.Id!);
        if (user is null)
            return IdentityResult.Failed(new IdentityError { Description = "Kullanıcı bulunamadı." });

        if (user.Id == actingUserId && (!m.IsActive || !m.IsAdmin))
            return IdentityResult.Failed(new IdentityError
            { Description = "Kendi hesabınızı pasif yapamaz veya yönetici yetkinizi kaldıramazsınız." });

        var deactivated = user.IsActive && !m.IsActive;
        user.FullName = m.FullName.Trim();
        user.Email = string.IsNullOrWhiteSpace(m.Email) ? null : m.Email.Trim();
        user.Department = m.Department?.Trim();
        user.IsActive = m.IsActive;

        var result = await um.UpdateAsync(user);
        if (!result.Succeeded) return result;

        var isAdmin = await um.IsInRoleAsync(user, Roles.Admin);
        if (m.IsAdmin && !isAdmin) result = await um.AddToRoleAsync(user, Roles.Admin);
        else if (!m.IsAdmin && isAdmin) result = await um.RemoveFromRoleAsync(user, Roles.Admin);
        if (!result.Succeeded) return result;

        // Pasif yapılan veya rolü değişen kullanıcının açık oturumlarını geçersiz kıl.
        if (deactivated || m.IsAdmin != isAdmin)
            await um.UpdateSecurityStampAsync(user);

        await events.RaiseAppsChangedAsync();
        return IdentityResult.Success;
    }

    public async Task<IdentityResult> ResetPasswordAsync(string userId, string newPassword)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await um.FindByIdAsync(userId);
        if (user is null)
            return IdentityResult.Failed(new IdentityError { Description = "Kullanıcı bulunamadı." });

        var token = await um.GeneratePasswordResetTokenAsync(user);
        var result = await um.ResetPasswordAsync(user, token, newPassword);
        if (result.Succeeded)
            await um.SetLockoutEndDateAsync(user, null);
        return result;
    }
}

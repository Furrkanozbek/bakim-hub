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
    /// <summary>Yönetim paneline erişir (Yönetici tipi / Admin rolü).</summary>
    public bool IsAdmin { get; init; }
    public string? TipId { get; init; }
    public string? TipAdi { get; init; }
    public DateTime? LastLoginAt { get; init; }
    /// <summary>Erişebildiği modül sayısı (tipten gelen + ek yetkiler).</summary>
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

    /// <summary>Kullanıcı tipi (rol id). Boşsa tipi yoktur; yalnız ek yetkileri görür.</summary>
    public string? TipId { get; set; }

    public bool IsActive { get; set; } = true;
}

/// <summary>
/// Kullanıcı yönetimi. Blazor Server devresinde uzun yaşayan UserManager/DbContext sorunlarını önlemek için
/// her işlem kendi DI scope'unda çalışır.
/// Yetki modeli: kullanıcının tipi (KullaniciTipiServisi) modüllerini belirler; "Yönetici" tipi Admin rolünü de verir.
/// </summary>
public sealed class UserAdminService(IServiceScopeFactory scopeFactory, HubEvents events)
{
    public async Task<List<UserListItem>> GetUsersAsync()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();

        var adminSet = (await (from ur in db.UserRoles
                               join r in db.Roles on ur.RoleId equals r.Id
                               where r.Name == Roles.Admin
                               select ur.UserId).ToListAsync()).ToHashSet();

        var tipler = await KullaniciTipiServisi.TipleriGetirAsync(db);
        var tipById = tipler.ToDictionary(t => t.Id);
        var tipIdleri = tipById.Keys.ToList();
        var kullaniciTipleri = (await db.UserRoles.AsNoTracking()
                .Where(ur => tipIdleri.Contains(ur.RoleId))
                .Select(ur => new { ur.UserId, ur.RoleId }).ToListAsync())
            .GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => g.First().RoleId);

        var erisimler = await KullaniciTipiServisi.TumErisimlerAsync(db);
        var aktifUygulamalar = (await db.Applications.AsNoTracking().Where(a => a.IsActive).Select(a => a.Id).ToListAsync())
            .ToHashSet();

        var users = await db.Users.AsNoTracking()
            .OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.UserName, u.FullName, u.Email, u.Department, u.IsActive, u.LastLoginAt })
            .ToListAsync();

        return users.Select(u =>
        {
            kullaniciTipleri.TryGetValue(u.Id, out var tipId);
            var tip = tipId is null ? null : tipById.GetValueOrDefault(tipId);
            return new UserListItem
            {
                Id = u.Id, UserName = u.UserName ?? "", FullName = u.FullName, Email = u.Email,
                Department = u.Department, IsActive = u.IsActive, LastLoginAt = u.LastLoginAt,
                IsAdmin = adminSet.Contains(u.Id), TipId = tip?.Id, TipAdi = tip?.Ad,
                AppCount = erisimler.TryGetValue(u.Id, out var e) ? e.Count(aktifUygulamalar.Contains) : 0
            };
        }).ToList();
    }

    public async Task<UserListItem?> GetUserAsync(string id)
        => (await GetUsersAsync()).FirstOrDefault(u => u.Id == id);

    public async Task<IdentityResult> CreateAsync(UserEditModel m)
    {
        if (string.IsNullOrWhiteSpace(m.Password))
            return Hata("Yeni kullanıcı için şifre zorunlu.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        var tipler = await KullaniciTipiServisi.TipleriGetirAsync(db);
        var tip = TipBul(tipler, m.TipId, out var tipHatasi);
        if (tipHatasi is not null) return Hata(tipHatasi);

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

        var roles = new List<string> { Roles.User };
        if (tip is not null) roles.Add(tip.Ad);
        if (tip?.Yonetici == true) roles.Add(Roles.Admin);
        result = await um.AddToRolesAsync(user, roles);
        if (result.Succeeded) m.Id = user.Id;
        await events.RaiseAppsChangedAsync();
        return result;
    }

    public async Task<IdentityResult> UpdateAsync(UserEditModel m, string actingUserId)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();

        var user = await um.FindByIdAsync(m.Id!);
        if (user is null) return Hata("Kullanıcı bulunamadı.");

        var tipler = await KullaniciTipiServisi.TipleriGetirAsync(db);
        var yeniTip = TipBul(tipler, m.TipId, out var tipHatasi);
        if (tipHatasi is not null) return Hata(tipHatasi);

        var roller = await um.GetRolesAsync(user);
        var eskiTip = tipler.FirstOrDefault(t => roller.Contains(t.Ad));
        var eskidenAdmin = roller.Contains(Roles.Admin);
        var yeniAdmin = yeniTip?.Yonetici == true;

        if (user.Id == actingUserId && (!m.IsActive || (eskidenAdmin && !yeniAdmin)))
            return Hata("Kendi hesabınızı pasif yapamaz veya Yönetici tipinden çıkaramazsınız.");

        // En az bir aktif yönetici kalmalı
        if (eskidenAdmin && user.IsActive && (!yeniAdmin || !m.IsActive) && await AktifYoneticiSayisiAsync(um) <= 1)
            return Hata("Sistemde en az bir aktif Yönetici kalmalı.");

        var deactivated = user.IsActive && !m.IsActive;
        user.FullName = m.FullName.Trim();
        user.Email = string.IsNullOrWhiteSpace(m.Email) ? null : m.Email.Trim();
        user.Department = m.Department?.Trim();
        user.IsActive = m.IsActive;

        var result = await um.UpdateAsync(user);
        if (!result.Succeeded) return result;

        // Tip: eskisini çıkar, yenisini ekle
        if (eskiTip?.Id != yeniTip?.Id)
        {
            var cikacak = tipler.Where(t => roller.Contains(t.Ad)).Select(t => t.Ad).ToList();
            if (cikacak.Count > 0)
            {
                result = await um.RemoveFromRolesAsync(user, cikacak);
                if (!result.Succeeded) return result;
            }
            if (yeniTip is not null)
            {
                result = await um.AddToRoleAsync(user, yeniTip.Ad);
                if (!result.Succeeded) return result;
            }
        }

        // Yönetim paneli (Admin rolü) tipe göre
        if (yeniAdmin && !eskidenAdmin) result = await um.AddToRoleAsync(user, Roles.Admin);
        else if (!yeniAdmin && eskidenAdmin) result = await um.RemoveFromRoleAsync(user, Roles.Admin);
        if (!result.Succeeded) return result;

        // Pasif yapılan ya da yönetici yetkisi değişen kullanıcının açık oturumları yenilensin.
        if (deactivated || yeniAdmin != eskidenAdmin)
            await um.UpdateSecurityStampAsync(user);

        await events.RaiseAppsChangedAsync();
        return IdentityResult.Success;
    }

    /// <summary>Kullanıcıyı siler (ek yetkileri ve kayıtlı kimlik bilgileri de silinir; denetim kayıtları kalır).</summary>
    public async Task<IdentityResult> DeleteAsync(string userId, string actingUserId)
    {
        if (userId == actingUserId) return Hata("Kendi hesabınızı silemezsiniz.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await um.FindByIdAsync(userId);
        if (user is null) return Hata("Kullanıcı bulunamadı.");

        if (user.IsActive && await um.IsInRoleAsync(user, Roles.Admin) && await AktifYoneticiSayisiAsync(um) <= 1)
            return Hata("Sistemde en az bir aktif Yönetici kalmalı.");

        var result = await um.DeleteAsync(user);
        if (result.Succeeded) await events.RaiseAppsChangedAsync();
        return result;
    }

    public async Task<IdentityResult> ResetPasswordAsync(string userId, string newPassword)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await um.FindByIdAsync(userId);
        if (user is null) return Hata("Kullanıcı bulunamadı.");

        var token = await um.GeneratePasswordResetTokenAsync(user);
        var result = await um.ResetPasswordAsync(user, token, newPassword);
        if (result.Succeeded)
            await um.SetLockoutEndDateAsync(user, null);
        return result;
    }

    // ---------------------------------------------------------------------

    private static KullaniciTipi? TipBul(List<KullaniciTipi> tipler, string? tipId, out string? hata)
    {
        hata = null;
        if (string.IsNullOrEmpty(tipId)) return null;
        var tip = tipler.FirstOrDefault(t => t.Id == tipId);
        if (tip is null) hata = "Seçilen kullanıcı tipi bulunamadı.";
        return tip;
    }

    private static async Task<int> AktifYoneticiSayisiAsync(UserManager<AppUser> um)
        => (await um.GetUsersInRoleAsync(Roles.Admin)).Count(u => u.IsActive);

    private static IdentityResult Hata(string mesaj) => IdentityResult.Failed(new IdentityError { Description = mesaj });
}

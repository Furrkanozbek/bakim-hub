using BakimHub.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services;

/// <param name="IsEnabled">Kullanıcıya ayrıca verilmiş ek yetki (UserAppMappings).</param>
/// <param name="TiptenGelir">Kullanıcının tipinde bu modül açık.</param>
public sealed record UserAppAccessRow(
    HubApplication App,
    bool IsEnabled,
    string? ExternalUserName,
    bool HasSecret,
    DateTime? CredentialUpdatedAt,
    bool TiptenGelir = false,
    string? TipAdi = null)
{
    /// <summary>Kullanıcı bu uygulamaya erişebiliyor mu (tipten ya da ek yetkiyle)?</summary>
    public bool Etkin => IsEnabled || TiptenGelir;
}

/// <summary>Uygulama tanımları ve kullanıcı-uygulama yetki/kimlik eşleştirmeleri.</summary>
public sealed class AppCatalogService(
    IDbContextFactory<HubDbContext> dbFactory,
    CredentialProtector protector,
    HubEvents events)
{
    // ---------- Uygulama tanımları (Admin) ----------

    public async Task<List<HubApplication>> GetAllAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Applications.AsNoTracking()
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name).ToListAsync();
    }

    public async Task<Dictionary<int, int>> GetUserCountsAsync()
    {
        // Tipten gelen + ek yetkiler (kullanıcı başına bir kez sayılır)
        await using var db = await dbFactory.CreateDbContextAsync();
        var erisimler = await KullaniciTipiServisi.TumErisimlerAsync(db);
        return erisimler.Values.SelectMany(x => x)
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
    }

    public async Task<HubApplication> SaveAsync(HubApplication input)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var name = input.Name.Trim();
        if (await db.Applications.AnyAsync(a => a.Name == name && a.Id != input.Id))
            throw new InvalidOperationException($"'{name}' adında bir uygulama zaten var.");

        HubApplication entity;
        if (input.Id == 0)
        {
            entity = new HubApplication { CreatedAt = DateTime.UtcNow };
            db.Applications.Add(entity);
        }
        else
        {
            entity = await db.Applications.FirstOrDefaultAsync(a => a.Id == input.Id)
                     ?? throw new InvalidOperationException("Uygulama bulunamadı.");
            entity.UpdatedAt = DateTime.UtcNow;
        }

        entity.Name = name;
        entity.Description = input.Description?.Trim();
        entity.Url = input.Url.Trim();
        entity.Icon = input.Icon;
        entity.IntegrationType = input.IntegrationType;
        entity.OpenMode = input.OpenMode;
        entity.SortOrder = input.SortOrder;
        entity.IsActive = input.IsActive;

        await db.SaveChangesAsync();
        await events.RaiseAppsChangedAsync();
        return entity;
    }

    public async Task DeleteAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var app = await db.Applications.FirstOrDefaultAsync(a => a.Id == id);
        if (app is null) return;
        db.Applications.Remove(app); // UserAppMappings cascade ile silinir
        await db.SaveChangesAsync();
        await events.RaiseAppsChangedAsync();
    }

    // ---------- Kullanıcının gördüğü uygulamalar ----------

    /// <summary>Kullanıcının erişebildiği aktif uygulamalar: tipinin modülleri + ek yetkileri.</summary>
    public async Task<List<HubApplication>> GetUserAppsAsync(string userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var idler = (await KullaniciTipiServisi.ErisimliUygulamaIdleriAsync(db, userId)).ToList();
        return await db.Applications.AsNoTracking()
            .Where(a => idler.Contains(a.Id) && a.IsActive)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name)
            .ToListAsync();
    }

    /// <summary>Kullanıcının bu uygulamaya aktif yetkisi varsa uygulamayı döner, yoksa null.</summary>
    public async Task<HubApplication?> GetUserAppAsync(string userId, int appId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var idler = (await KullaniciTipiServisi.ErisimliUygulamaIdleriAsync(db, userId)).ToList();
        if (!idler.Contains(appId)) return null;
        return await db.Applications.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appId && a.IsActive);
    }

    /// <summary>Hub içindeki tüm aktif modüller (adres kontrolü için: yetkisi olmayan modül sayfası açılmaz).</summary>
    public async Task<List<HubApplication>> GetHubModulesAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Applications.AsNoTracking()
            .Where(a => a.IntegrationType == IntegrationType.HubModule && a.IsActive).ToListAsync();
    }

    // ---------- Yetki / kimlik eşleştirme ----------

    /// <summary>Tüm uygulamalar + bu kullanıcının her biri için yetki durumu.</summary>
    public async Task<List<UserAppAccessRow>> GetAccessMatrixAsync(string userId, bool onlyEnabled = false)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var apps = await db.Applications.AsNoTracking()
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name).ToListAsync();
        var maps = await db.UserAppMappings.AsNoTracking()
            .Where(m => m.UserId == userId).ToDictionaryAsync(m => m.ApplicationId);
        var (tiptenGelen, tipAdi) = await KullaniciTipiServisi.TiptenGelenlerAsync(db, userId);

        var rows = apps.Select(a =>
        {
            maps.TryGetValue(a.Id, out var m);
            return new UserAppAccessRow(a, m?.IsEnabled == true, m?.ExternalUserName,
                !string.IsNullOrEmpty(m?.ProtectedSecret), m?.CredentialUpdatedAt,
                tiptenGelen.Contains(a.Id), tipAdi);
        });
        if (onlyEnabled) rows = rows.Where(r => r.Etkin && r.App.IsActive);
        return rows.ToList();
    }

    public async Task SetAccessAsync(string userId, int appId, bool enabled)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var map = await GetOrCreateMappingAsync(db, userId, appId);
        map.IsEnabled = enabled;
        map.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await events.RaiseAppsChangedAsync();
    }

    /// <summary>
    /// Harici kimlik bilgisini kaydeder. <paramref name="newSecret"/> boş/null ise mevcut şifre korunur,
    /// sadece kullanıcı adı güncellenir.
    /// </summary>
    public async Task SetCredentialAsync(string userId, int appId, string? externalUserName, string? newSecret)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var map = await GetOrCreateMappingAsync(db, userId, appId);
        map.ExternalUserName = string.IsNullOrWhiteSpace(externalUserName) ? null : externalUserName.Trim();
        if (!string.IsNullOrEmpty(newSecret))
            map.ProtectedSecret = protector.Protect(userId, newSecret);
        map.CredentialUpdatedAt = DateTime.UtcNow;
        map.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    public async Task ClearCredentialAsync(string userId, int appId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var map = await db.UserAppMappings.FirstOrDefaultAsync(m => m.UserId == userId && m.ApplicationId == appId);
        if (map is null) return;
        map.ExternalUserName = null;
        map.ProtectedSecret = null;
        map.CredentialUpdatedAt = DateTime.UtcNow;
        map.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    private static async Task<UserAppMapping> GetOrCreateMappingAsync(HubDbContext db, string userId, int appId)
    {
        var map = await db.UserAppMappings.FirstOrDefaultAsync(m => m.UserId == userId && m.ApplicationId == appId);
        if (map is not null) return map;

        if (!await db.Applications.AnyAsync(a => a.Id == appId))
            throw new InvalidOperationException("Uygulama bulunamadı.");

        map = new UserAppMapping { UserId = userId, ApplicationId = appId, IsEnabled = false };
        db.UserAppMappings.Add(map);
        return map;
    }
}

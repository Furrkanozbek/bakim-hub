using BakimHub.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services;

public sealed class AuditService(IDbContextFactory<HubDbContext> dbFactory, ILogger<AuditService> logger)
{
    public async Task LogAsync(
        AuditAction action,
        string? userId,
        string? userName,
        bool success = true,
        int? applicationId = null,
        string? details = null,
        string? ipAddress = null,
        string? userAgent = null)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            db.AuditLogs.Add(new AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Action = action,
                Success = success,
                UserId = userId,
                UserName = Truncate(userName, 256),
                ApplicationId = applicationId,
                Details = Truncate(details, 2000),
                IpAddress = Truncate(ipAddress, 64),
                UserAgent = Truncate(userAgent, 512)
            });
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // Denetim kaydı yazılamaması asıl işlemi durdurmamalı, ama mutlaka loglanmalı.
            logger.LogError(ex, "Audit kaydı yazılamadı: {Action} {User}", action, userName);
        }
    }

    public Task LogHttpAsync(AuditAction action, HttpContext http, bool success = true,
        int? applicationId = null, string? details = null, string? userIdOverride = null, string? userNameOverride = null)
        => LogAsync(action,
            userIdOverride ?? http.User.GetUserId(),
            userNameOverride ?? http.User.Identity?.Name,
            success, applicationId, details,
            http.Connection.RemoteIpAddress?.ToString(),
            http.Request.Headers.UserAgent.ToString());

    public async Task<List<AuditLog>> SearchAsync(string? text, AuditAction? action, int days, int max = 1000)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var since = DateTime.UtcNow.AddDays(-days);
        var q = db.AuditLogs.AsNoTracking().Where(x => x.Timestamp >= since);
        if (action is not null) q = q.Where(x => x.Action == action);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var t = text.Trim();
            q = q.Where(x => (x.UserName != null && x.UserName.Contains(t))
                          || (x.Details != null && x.Details.Contains(t))
                          || (x.IpAddress != null && x.IpAddress.Contains(t)));
        }
        return await q.OrderByDescending(x => x.Timestamp).Take(max).ToListAsync();
    }

    private static string? Truncate(string? s, int max)
        => s is null || s.Length <= max ? s : s[..max];
}

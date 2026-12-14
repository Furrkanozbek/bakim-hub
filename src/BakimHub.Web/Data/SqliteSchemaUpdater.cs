using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Data;

/// <summary>
/// Sadece SQLite geliştirme modu için: modele sonradan eklenen TABLOLARI mevcut veritabanı dosyasına,
/// içindeki veriyi silmeden ekler. (Mevcut tabloya eklenen kolonları eklemez.)
/// SQL Server'da bu iş EF Core migration'larıyla yapılır.
/// </summary>
public static partial class SqliteSchemaUpdater
{
    [GeneratedRegex(@"^CREATE TABLE ""(?<t>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex CreateTableRegex();

    [GeneratedRegex(@"^CREATE (UNIQUE )?INDEX ""[^""]+"" ON ""(?<t>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex CreateIndexRegex();

    [GeneratedRegex(@";\s*(?:\r?\n|$)")]
    private static partial Regex StatementSplitRegex();

    public static async Task AddMissingTablesAsync(HubDbContext db, ILogger logger)
    {
        var existing = (await db.Database
                .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'table'")
                .ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var statements = StatementSplitRegex()
            .Split(db.Database.GenerateCreateScript())
            .Select(s => s.Trim())
            .Where(s => s.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase));

        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sql in statements)
        {
            var tableMatch = CreateTableRegex().Match(sql);
            var indexMatch = CreateIndexRegex().Match(sql);
            var table = tableMatch.Success ? tableMatch.Groups["t"].Value
                      : indexMatch.Success ? indexMatch.Groups["t"].Value
                      : null;

            if (table is null || (existing.Contains(table) && !added.Contains(table))) continue;

            await db.Database.ExecuteSqlRawAsync(sql);
            if (tableMatch.Success)
            {
                added.Add(table);
                logger.LogInformation("SQLite: yeni tablo eklendi → {Table}", table);
            }
        }
    }
}

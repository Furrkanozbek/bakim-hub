using System.Globalization;
using BakimHub.Web.Data;
using BYTakip.Core.Varliklar;
using BYTakip.Infrastructure;
using BYTakip.Infrastructure.Veri;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services.ByTakip;

public sealed record YanlisTipKaydi(
    int OlumsuzlukId,
    string Makina,
    string IsAdi,
    string Durum,
    int? ExcelNo,
    string WoKodlari,
    string Tipler,
    DateTime Olusturma);

public sealed record YanlisTipSilmeSonucu(int Silinen, int SilinenIsEmri, string YedekDosyasi, List<int> Atlanan);

/// <summary>
/// Fiix senkronuyla içeri alınmış ama alınmaması gereken bakım tipinden (ör. Planlı Bakım) gelen olumsuzlukları bulur
/// ve (kullanıcı onayıyla) BY Takip'ten kalıcı olarak siler. Silmeden önce veritabanının tam yedeği alınır.
/// </summary>
public sealed class ByYanlisTipServisi(
    IDbContextFactory<AppDbContext> byDb,
    FiixBanburyKaynagi kaynak,
    OlumsuzlukServisi olumsuzluklar,
    AuditService audit,
    ILogger<ByYanlisTipServisi> logger)
{
    /// <summary>
    /// Seçilen kayıtları siler. Yalnızca şu an hâlâ "yanlış tip" sayılan kayıtlar silinir; diğerleri atlanır.
    /// Önce SQLite "VACUUM INTO" ile tutarlı bir yedek alınır (geri dönüş: Hub kapalıyken yedeği bytakip.db yerine koymak).
    /// </summary>
    public async Task<YanlisTipSilmeSonucu> SilAsync(IReadOnlyCollection<int> secilenIdler, string? bakimTipleri,
        string kullaniciId, string kullaniciAdi, CancellationToken ct = default)
    {
        var (gecerli, _) = await BulAsync(bakimTipleri, ct);
        var gecerliIdler = gecerli.Select(k => k.OlumsuzlukId).ToHashSet();
        var silinecek = secilenIdler.Where(gecerliIdler.Contains).Distinct().ToList();
        var atlanan = secilenIdler.Where(id => !gecerliIdler.Contains(id)).Distinct().ToList();
        if (silinecek.Count == 0)
            return new YanlisTipSilmeSonucu(0, 0, "", atlanan);

        await using var db = await byDb.CreateDbContextAsync(ct);

        // 1) Yedek
        var dbYolu = db.Database.GetDbConnection().DataSource;
        var klasor = Path.GetDirectoryName(Path.GetFullPath(dbYolu)) ?? ".";
        var yedek = Path.Combine(klasor, $"bytakip.db.temizlik-oncesi-{DateTime.Now:yyyyMMdd-HHmmss}");
        await db.Database.ExecuteSqlRawAsync("VACUUM INTO {0}", new object[] { yedek }, ct);
        if (!File.Exists(yedek))
            throw new InvalidOperationException("Yedek alınamadı; silme yapılmadı.");

        // 2) Silme (tek işlem)
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var isEmirleri = await db.IsEmirleri.Where(w => w.OlumsuzlukId != null && silinecek.Contains(w.OlumsuzlukId.Value)).ToListAsync(ct);
        db.IsEmirleri.RemoveRange(isEmirleri);
        foreach (var o in await db.Olumsuzluklar.Where(o => o.OlasiTekrarId != null && silinecek.Contains(o.OlasiTekrarId.Value)).ToListAsync(ct))
        {
            o.OlasiTekrarId = null;
            o.OlasiTekrarSkoru = null;
        }
        var kayitlar = await db.Olumsuzluklar.Where(o => silinecek.Contains(o.Id)).ToListAsync(ct);
        db.Olumsuzluklar.RemoveRange(kayitlar);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        olumsuzluklar.DegistiBildir();
        var ozet = $"BY Takip: yanlış bakım tipinden gelen {kayitlar.Count} olumsuzluk ve {isEmirleri.Count} iş emri silindi " +
                   $"(#{string.Join(", #", silinecek)}). Yedek: {yedek}";
        logger.LogWarning("{Ozet}", ozet);
        await audit.LogAsync(AuditAction.ByKayitSilindi, kullaniciId, kullaniciAdi, details: ozet);
        return new YanlisTipSilmeSonucu(kayitlar.Count, isEmirleri.Count, yedek, atlanan);
    }

    public async Task<(List<YanlisTipKaydi> Kayitlar, List<string> KabulEdilenTipler)> BulAsync(string? bakimTipleri, CancellationToken ct = default)
    {
        var kabul = (await kaynak.BakimTipleriniCozAsync(bakimTipleri, ct)).Select(t => t.Ad).ToList();
        if (kabul.Count == 0) return (new(), kabul);

        var tr = new CultureInfo("tr-TR");
        bool KabulMu(string? tip) => tip is not null
            && kabul.Any(k => string.Compare(k, tip.Trim(), tr, CompareOptions.IgnoreCase) == 0);

        await using var db = await byDb.CreateDbContextAsync(ct);
        var adaylar = await db.Olumsuzluklar
            .AsNoTracking()
            .Include(o => o.IsEmirleri)
            .Where(o => o.IsEmirleri.Any(w => w.RaporTuru != null && w.RaporTuru.Contains("Fiix")))
            .ToListAsync(ct);

        var liste = adaylar
            .Where(o => o.IsEmirleri.Count > 0 && !o.IsEmirleri.Any(w => KabulMu(w.Tip)))
            .Select(o => new YanlisTipKaydi(
                o.Id,
                o.Makina,
                o.IsAdi,
                o.Durum.ToString(),
                o.Kaynak == KayitKaynagi.Bakim ? o.KaynakNo : null,
                string.Join(", ", o.IsEmirleri.Select(w => w.NoMetni)),
                string.Join(", ", o.IsEmirleri.Select(w => w.Tip ?? "?").Distinct()),
                o.OlusturmaZamani))
            .OrderBy(k => k.ExcelNo ?? int.MaxValue).ThenBy(k => k.OlumsuzlukId)
            .ToList();
        return (liste, kabul);
    }
}

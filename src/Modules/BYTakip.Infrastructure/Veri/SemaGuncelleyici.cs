using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BYTakip.Infrastructure.Veri;

/// <summary>
/// Mevcut bytakip.db dosyasını, içindeki verileri koruyarak yeni sürümün şemasına yükseltir.
/// Sürüm SQLite "PRAGMA user_version" ile tutulur. Yükseltmeden önce veritabanının yedeği alınır.
/// </summary>
public static class SemaGuncelleyici
{
    public const int GuncelSurum = 2;

    /// <summary>
    /// v1 → v2: İş emirlerinde WO numarası artık zorunlu değil (Düzeltici Bakım raporu); arıza anahtarı,
    /// rapor türü, arıza bitişi, bakımcı ve tamamlama notu eklendi. Olumsuzluklara "olası tekrar" alanları eklendi.
    /// SQLite sütun kısıtını değiştiremediği için IsEmirleri tablosu yeniden oluşturulur ve veriler kopyalanır.
    /// </summary>
    internal const string Surum2Sql = """
        CREATE TABLE "IsEmirleri_v2" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_IsEmirleri" PRIMARY KEY AUTOINCREMENT,
            "WoKodu" INTEGER NULL,
            "ArizaAnahtari" TEXT NOT NULL DEFAULT '',
            "RaporTuru" TEXT NULL,
            "Aciklama" TEXT NOT NULL,
            "Durum" TEXT NULL,
            "Oncelik" TEXT NULL,
            "Tip" TEXT NULL,
            "OlusturmaTarihi" TEXT NULL,
            "TerminTarihi" TEXT NULL,
            "GecikmeGun" INTEGER NULL,
            "GorevAciklamasi" TEXT NULL,
            "AtananKisi" TEXT NULL,
            "Varlik" TEXT NULL,
            "TamamlayanKisi" TEXT NULL,
            "GorevTamamlanmaTarihi" TEXT NULL,
            "ArizaBitisi" TEXT NULL,
            "Bakimci" TEXT NULL,
            "TamamlamaNotu" TEXT NULL,
            "Makina" TEXT NOT NULL,
            "Sonuc" TEXT NULL,
            "Kategori" TEXT NULL,
            "KontrolSorusu" TEXT NULL,
            "UstWoKodu" INTEGER NULL,
            "Tetikleyen" TEXT NULL,
            "Sicil" TEXT NULL,
            "TeknisyenNotu" TEXT NULL,
            "OpenWorkAcik" INTEGER NOT NULL,
            "IlkGorulme" TEXT NOT NULL,
            "SonGorulme" TEXT NOT NULL,
            "SonRaporZamani" TEXT NULL,
            "KapanmaTespitZamani" TEXT NULL,
            "OlumsuzlukId" INTEGER NULL,
            CONSTRAINT "FK_IsEmirleri_Olumsuzluklar_OlumsuzlukId" FOREIGN KEY ("OlumsuzlukId") REFERENCES "Olumsuzluklar" ("Id") ON DELETE SET NULL
        );
        INSERT INTO "IsEmirleri_v2" (
            "Id", "WoKodu", "ArizaAnahtari", "RaporTuru", "Aciklama", "Durum", "Oncelik", "Tip", "OlusturmaTarihi",
            "TerminTarihi", "GecikmeGun", "GorevAciklamasi", "AtananKisi", "Varlik", "TamamlayanKisi", "GorevTamamlanmaTarihi",
            "Makina", "Sonuc", "Kategori", "KontrolSorusu", "UstWoKodu", "Tetikleyen", "Sicil", "TeknisyenNotu",
            "OpenWorkAcik", "IlkGorulme", "SonGorulme", "SonRaporZamani", "KapanmaTespitZamani", "OlumsuzlukId")
        SELECT
            "Id", "WoKodu", '', 'OpenWork', "Aciklama", "Durum", "Oncelik", "Tip", "OlusturmaTarihi",
            "TerminTarihi", "GecikmeGun", "GorevAciklamasi", "AtananKisi", "Varlik", "TamamlayanKisi", "GorevTamamlanmaTarihi",
            "Makina", "Sonuc", "Kategori", "KontrolSorusu", "UstWoKodu", "Tetikleyen", "Sicil", "TeknisyenNotu",
            "OpenWorkAcik", "IlkGorulme", "SonGorulme", "SonRaporZamani", "KapanmaTespitZamani", "OlumsuzlukId"
        FROM "IsEmirleri";
        DROP TABLE "IsEmirleri";
        ALTER TABLE "IsEmirleri_v2" RENAME TO "IsEmirleri";
        CREATE UNIQUE INDEX "IX_IsEmirleri_WoKodu" ON "IsEmirleri" ("WoKodu");
        CREATE INDEX "IX_IsEmirleri_ArizaAnahtari" ON "IsEmirleri" ("ArizaAnahtari");
        CREATE INDEX "IX_IsEmirleri_Makina" ON "IsEmirleri" ("Makina");
        CREATE INDEX "IX_IsEmirleri_OlumsuzlukId" ON "IsEmirleri" ("OlumsuzlukId");
        ALTER TABLE "Olumsuzluklar" ADD COLUMN "OlasiTekrarId" INTEGER NULL;
        ALTER TABLE "Olumsuzluklar" ADD COLUMN "OlasiTekrarSkoru" REAL NULL;
        """;

    /// <param name="yeniOlusturuldu">EnsureCreated veritabanını şimdi oluşturduysa true (şema zaten günceldir).</param>
    public static async Task GuncelleAsync(AppDbContext db, bool yeniOlusturuldu, string veritabaniYolu, ILogger? log,
        CancellationToken ct = default)
    {
        var baglanti = db.Database.GetDbConnection();
        if (baglanti.State != System.Data.ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (yeniOlusturuldu)
            {
                await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = " + GuncelSurum + ";", ct);
                return;
            }

            var surum = Convert.ToInt32(await TekDeger(baglanti, "PRAGMA user_version;", ct));
            if (surum >= GuncelSurum) return;

            if (surum < 2)
            {
                // Şema zaten yeni ise (ör. sürüm numarası yazılamadan kapanmış) yalnızca numarayı güncelle
                var sutunVar = Convert.ToInt32(await TekDeger(baglanti,
                    "SELECT COUNT(*) FROM pragma_table_info('IsEmirleri') WHERE name = 'ArizaAnahtari';", ct)) > 0;
                if (!sutunVar)
                {
                    Yedekle(veritabaniYolu, log);
                    await using var islem = await db.Database.BeginTransactionAsync(ct);
                    foreach (var komut in Surum2Sql.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        await db.Database.ExecuteSqlRawAsync(komut, ct);
                    await islem.CommitAsync(ct);
                    log?.LogInformation("Veritabanı şeması sürüm 2'ye yükseltildi (veriler korundu).");
                }
            }

            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = " + GuncelSurum + ";", ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<object?> TekDeger(DbConnection baglanti, string sql, CancellationToken ct)
    {
        await using var komut = baglanti.CreateCommand();
        komut.CommandText = sql;
        return await komut.ExecuteScalarAsync(ct);
    }

    private static void Yedekle(string veritabaniYolu, ILogger? log)
    {
        try
        {
            if (!File.Exists(veritabaniYolu)) return;
            var yedek = $"{veritabaniYolu}.yedek-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(veritabaniYolu, yedek, overwrite: false);
            log?.LogInformation("Veritabanı yedeklendi: {Yedek}", yedek);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Veritabanı yedeği alınamadı");
        }
    }
}

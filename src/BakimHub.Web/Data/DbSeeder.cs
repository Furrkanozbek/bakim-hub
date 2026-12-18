using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Data;

public static class DbSeeder
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration config)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbSeeder");
        var db = sp.GetRequiredService<HubDbContext>();

        if (db.Database.IsSqlite())
        {
            // Geliştirme modu: şema doğrudan modelden oluşturulur (SQL Server migration'ları kullanılmaz).
            // Yeni tablolar mevcut dosyaya otomatik eklenir; mevcut tabloya kolon eklenirse
            // App_Data\bakimhub.db dosyasını silip uygulamayı yeniden başlatın.
            if (!await db.Database.EnsureCreatedAsync())
                await SqliteSchemaUpdater.AddMissingTablesAsync(db, logger);
            logger.LogInformation("SQLite veritabanı hazır: {Path}", db.Database.GetDbConnection().DataSource);
        }
        else
        {
            if (!db.Database.GetMigrations().Any())
                throw new InvalidOperationException(
                    "SQL Server için migration bulunamadı. 'dotnet ef migrations add InitialCreate --project src/BakimHub.Web --output-dir Data/Migrations' çalıştırın.");
            await db.Database.MigrateAsync();
        }

        var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { Roles.Admin, Roles.User })
        {
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole(role));
        }

        var userManager = sp.GetRequiredService<UserManager<AppUser>>();
        var adminUserName = config["Seed:AdminUserName"] ?? "admin";
        var admin = await userManager.FindByNameAsync(adminUserName);
        if (admin is null)
        {
            var password = config["Seed:AdminPassword"];
            if (string.IsNullOrWhiteSpace(password))
            {
                logger.LogWarning("Seed:AdminPassword tanımlı değil; ilk yönetici oluşturulmadı.");
                return;
            }

            admin = new AppUser
            {
                UserName = adminUserName,
                FullName = "Sistem Yöneticisi",
                Department = "Bakım",
                Email = config["Seed:AdminEmail"],
                EmailConfirmed = true,
                IsActive = true
            };
            var result = await userManager.CreateAsync(admin, password);
            if (!result.Succeeded)
            {
                logger.LogError("Yönetici oluşturulamadı: {Errors}",
                    string.Join("; ", result.Errors.Select(e => e.Description)));
                return;
            }
            await userManager.AddToRolesAsync(admin, new[] { Roles.Admin, Roles.User });
            logger.LogInformation("İlk yönetici oluşturuldu: {User}", adminUserName);
        }

        if (!await db.Applications.AnyAsync())
        {
            // İlk kurulum: bilinen uygulamaları ekle ve yöneticiye ata.
            var apps = KnownApplications().ToList();
            db.Applications.AddRange(apps);
            await db.SaveChangesAsync();

            db.UserAppMappings.AddRange(apps.Select(a => new UserAppMapping
            {
                UserId = admin.Id, ApplicationId = a.Id, IsEnabled = true
            }));
            await db.SaveChangesAsync();
        }
        else
        {
            // "Arıza Analiz" (/ariza-analiz) olarak eklenmiş 5 Neden modülü artık "5 Why Analiz" (/5-why-analiz).
            // Kayıt silinmez, yeniden adlandırılır: tiplerin ve kullanıcıların modül yetkileri (uygulama id'si) korunur.
            // "Arıza Analiz" adı ve adresi ileride eklenecek ayrı modüle kalır.
            var eskiBesWhy = await db.Applications.FirstOrDefaultAsync(a =>
                a.Url == "/ariza-analiz" && a.IntegrationType == IntegrationType.HubModule);
            if (eskiBesWhy is not null && !await db.Applications.AnyAsync(a => a.Url == BesWhyAdresi))
            {
                var yeni = KnownApplications().First(a => a.Url == BesWhyAdresi);
                eskiBesWhy.Name = yeni.Name;
                eskiBesWhy.Url = yeni.Url;
                eskiBesWhy.Description = yeni.Description;
                eskiBesWhy.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
                logger.LogInformation("Uygulama yeniden adlandırıldı: Arıza Analiz → {App} ({Url})", yeni.Name, yeni.Url);
            }

            // Önceki sürümün örnek (example.*) adreslerini gerçek adreslerle değiştir.
            // Admin panelinden elle girilmiş adreslere dokunulmaz.
            var known = KnownApplications().ToDictionary(a => a.Name);
            // Eski adresler: örnek (example.*) ve ayrı çalışan BY Takip (localhost:5080) → artık Hub modülü
            var placeholders = await db.Applications
                .Where(a => a.Url.Contains("example.") || a.Url.StartsWith("http://localhost:5080"))
                .ToListAsync();
            foreach (var app in placeholders)
            {
                if (!known.TryGetValue(app.Name, out var k) || k.Url.Contains("example.")) continue;
                app.Url = k.Url;
                app.Description = k.Description;
                app.IntegrationType = k.IntegrationType;
                app.OpenMode = k.OpenMode;
                app.UpdatedAt = DateTime.UtcNow;
                logger.LogInformation("Uygulama adresi güncellendi: {App} → {Url}", app.Name, app.Url);
            }
            await db.SaveChangesAsync();

            // Sonradan eklenen Hub modüllerini (ör. Hava Kaçak Bildirimi) mevcut kuruluma da ekle ve yöneticiye ata.
            // Aynı adres ya da aynı adla kayıt varsa (admin silmiş/değiştirmiş olabilir) dokunulmaz.
            foreach (var modul in KnownApplications().Where(a => a.IntegrationType == IntegrationType.HubModule))
            {
                if (await db.Applications.AnyAsync(a => a.Url == modul.Url || a.Name == modul.Name)) continue;
                db.Applications.Add(modul);
                await db.SaveChangesAsync();
                db.UserAppMappings.Add(new UserAppMapping { UserId = admin.Id, ApplicationId = modul.Id, IsEnabled = true });
                await db.SaveChangesAsync();
                logger.LogInformation("Yeni Hub modülü eklendi: {App} ({Url})", modul.Name, modul.Url);
            }
        }

        // Kullanıcı tipleri (Yönetici, BY Mekanik Yönetici, …) ve tiplere göre modüller.
        await BakimHub.Web.Services.KullaniciTipiServisi.KurAsync(sp, db, logger);
    }

    private const string BesWhyAdresi = BakimHub.Web.Services.FiveWhy.FiveWhyServisi.ModulAdresi;

    /// <summary>Bakım departmanının bilinen uygulamaları (ilk kurulumda eklenir).</summary>
    private static IEnumerable<HubApplication> KnownApplications() => new HubApplication[]
    {
        new() { Name = "Kalibrasyon Takip", Icon = "Speed", SortOrder = 10,
                Url = "https://pwwwapptr126-01.ptg.local/TPL/CalibrationApp/Dashboard/Index",
                Description = "Ölçüm cihazı kalibrasyon planı ve kayıtları",
                IntegrationType = IntegrationType.DirectLink, OpenMode = OpenMode.Embedded },
        new() { Name = "BY Olumsuzluk Takip", Icon = "ReportProblem", SortOrder = 20,
                // Hub modülü (Modules/ByTakip); veri Fiix API'den senkronlanır.
                Url = "/by",
                Description = "Banbury olumsuzluk kayıtları, YZ önceliklendirme ve bakım takip listesi",
                IntegrationType = IntegrationType.HubModule, OpenMode = OpenMode.Embedded },
        new() { Name = "Hava Kaçak Bildirimi", Icon = "Air", SortOrder = 25,
                // Hub modülü (Modules/HavaKacak): bildirim listesi, QR etiketleri, ayarlar. Formun kendisi /hk (QR ile açılır).
                Url = "/hava-kacak",
                Description = "QR ile hava kaçağı bildirimi; Fiix'te Düzeltici Bakım iş emri açar",
                IntegrationType = IntegrationType.HubModule, OpenMode = OpenMode.Embedded },
        new() { Name = "Fiix İş Emri", Icon = "Assignment", SortOrder = 27,
                // Hub modülü (Modules/IsEmri): formdan ya da Excel'den toplu Fiix iş emri + labor task açar.
                Url = "/is-emri",
                Description = "Fiix'te iş emri açma (makine, bakım tipi, öncelik, atama, labor task) ve Excel ile toplu yükleme",
                IntegrationType = IntegrationType.HubModule, OpenMode = OpenMode.Embedded },
        new() { Name = "5 Why Analiz", Icon = "Analytics", SortOrder = 30,
                // Hub modülü (Modules/FiveWhy): 1 saati geçen duruşlar için 5 Neden analizi (Fiix'ten otomatik)
                Url = BesWhyAdresi,
                Description = "1 saati geçen duruşlar için 5 Neden kök neden analizi ve çözüm; kısım yöneticisine düşer",
                IntegrationType = IntegrationType.HubModule, OpenMode = OpenMode.Embedded },
        new() { Name = "Fiix CMMS", Icon = "Build", SortOrder = 40,
                // Fiix girişi (auth.fiix.software) iframe'e izin vermiyor (X-Frame-Options: DENY) → yeni sekme.
                Url = "https://prometeontr1.fiix.software",
                Description = "Bakım yönetim sistemi (Fiix)",
                IntegrationType = IntegrationType.ExternalSso, OpenMode = OpenMode.NewTab }
    };
}

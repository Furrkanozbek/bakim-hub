using BakimHub.Web.Components;
using BakimHub.Web.Data;
using BakimHub.Web.Endpoints;
using System.Globalization;
using System.Net;
using BakimHub.Web.Services;
using BakimHub.Web.Services.Fiix;
using BakimHub.Web.Services.ByTakip;
using BakimHub.Web.Services.HavaKacak;
using BakimHub.Web.Services.IsEmri;
using BakimHub.Web.Services.FiveWhy;
using System.Threading.RateLimiting;
using BYTakip.Infrastructure;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

// ---------- UI ----------
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddMudServices();

// ---------- Veritabanı ----------
// Database:Provider = "SqlServer" (canlı, varsayılan) veya "Sqlite" (kurulumsuz geliştirme)
var dbProvider = builder.Configuration["Database:Provider"] ?? "SqlServer";
var useSqlite = dbProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase);
var connectionString = builder.Configuration.GetConnectionString("HubDb")
    ?? throw new InvalidOperationException("ConnectionStrings:HubDb tanımlı değil.");

if (useSqlite)
{
    // Göreli dosya yolunu proje klasöründeki App_Data altına sabitle.
    var csb = new SqliteConnectionStringBuilder(connectionString);
    if (!Path.IsPathRooted(csb.DataSource))
    {
        var dataDir = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
        Directory.CreateDirectory(dataDir);
        csb.DataSource = Path.Combine(dataDir, csb.DataSource);
    }
    connectionString = csb.ToString();
}

builder.Services.AddDbContextFactory<HubDbContext>(o =>
{
    if (useSqlite) o.UseSqlite(connectionString);
    else o.UseSqlServer(connectionString);
});
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

// ---------- Data Protection (harici parolaların şifrelenmesi) ----------
builder.Services.AddDataProtection()
    .SetApplicationName("BakimHub")
    .PersistKeysToDbContext<HubDbContext>();

// ---------- Kimlik doğrulama / yetkilendirme ----------
builder.Services.AddIdentity<AppUser, IdentityRole>(o =>
    {
        o.Password.RequiredLength = 8;
        o.Password.RequireDigit = true;
        o.Password.RequireLowercase = true;
        o.Password.RequireUppercase = true;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.User.RequireUniqueEmail = false;
        o.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<HubDbContext>()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<HubClaimsPrincipalFactory>();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = ".BakimHub.Auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.LoginPath = "/Account/Login";
    o.LogoutPath = "/Account/Logout";
    o.AccessDeniedPath = "/Account/AccessDenied";
    o.ExpireTimeSpan = TimeSpan.FromHours(10); // bir vardiya
    o.SlidingExpiration = true;
});

// Pasif yapılan / rolü değişen kullanıcıların cookie'leri en geç 5 dk içinde geçersiz olur.
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(5));

builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

// ---------- Uygulama servisleri ----------
builder.Services.AddSingleton<HubEvents>();
builder.Services.AddSingleton<CredentialProtector>();
builder.Services.AddSingleton<AuditService>();
builder.Services.AddSingleton<AppCatalogService>();
builder.Services.AddSingleton<UserAdminService>();
builder.Services.AddSingleton<KullaniciTipiServisi>();   // kullanıcı tipleri ve tiplere göre modül yetkileri
builder.Services.AddScoped<WorkspaceState>();

// ---------- Fiix CMMS API ----------
// Yönlendirmeler otomatik izlenmez (POST'u GET'e çevirip imzayı bozar); test ekranı yönlendirmeyi raporlar.
// Kurumsal proxy varsa Windows oturumunun kimliğiyle geçilir.
builder.Services.AddHttpClient(FiixService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        DefaultProxyCredentials = CredentialCache.DefaultCredentials
    });
// Dosya (fotoğraf) yüklemeleri yavaş bağlantıda 20 sn'yi aşabilir
builder.Services.AddHttpClient(FiixService.UploadHttpClientName, c => c.Timeout = TimeSpan.FromSeconds(120))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        DefaultProxyCredentials = CredentialCache.DefaultCredentials
    });
builder.Services.AddSingleton<FiixService>();
builder.Services.AddSingleton<FiixWorkOrderService>();

// ---------- Hava kaçak bildirim formu (QR, /hk) ----------
// Fiix'te Düzeltici Bakım iş emri açar; formu anonim de gönderilebildiği için IP başına hız sınırı uygulanır.
builder.Services.AddSingleton<HavaKacakVarlikServisi>();
builder.Services.AddSingleton<HavaKacakServisi>();
builder.Services.AddHostedService<HavaKacakYenidenDeneyici>();

// ---------- Fiix İş Emri modülü (/is-emri) ----------
// Formdan ya da Excel'den Fiix'te iş emri + labor task açar. Ayarlar: appsettings → FiixIsEmri (hepsi isteğe bağlı).
builder.Services.Configure<FiixIsEmriAyarlari>(builder.Configuration.GetSection(FiixIsEmriAyarlari.Bolum));
builder.Services.AddSingleton<FiixCeviriServisi>();   // Fiix değerlerinin ekrandaki Türkçe adları + muayene sonuç adları
builder.Services.AddSingleton<FiixIsEmriServisi>();

// ---------- 5 Why Analiz modülü (/5-why-analiz) ----------
// Fiix'te 1 saati geçen duruşlar için 5 Neden analizi açar (ayrı SQLite: App_Data/5-why/5-why.db).
builder.Services.Configure<FiveWhyAyarlari>(builder.Configuration.GetSection(FiveWhyAyarlari.Bolum));
var fiveWhyKlasoru = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "5-why");
// Modül eskiden "Arıza Analiz" idi: App_Data/ariza-analiz içindeki veriyi (analizler, Fiix kod önbelleği) bir kez taşı
var eskiAnalizKlasoru = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "ariza-analiz");
if (Directory.Exists(eskiAnalizKlasoru) && !File.Exists(Path.Combine(fiveWhyKlasoru, "5-why.db")))
{
    Directory.CreateDirectory(fiveWhyKlasoru);
    foreach (var dosya in Directory.GetFiles(eskiAnalizKlasoru))
        File.Move(dosya, Path.Combine(fiveWhyKlasoru, Path.GetFileName(dosya).Replace("ariza-analiz.db", "5-why.db")));
    try { Directory.Delete(eskiAnalizKlasoru); } catch (IOException) { }
}
Directory.CreateDirectory(fiveWhyKlasoru);
builder.Services.AddDbContextFactory<FiveWhyDbContext>(o =>
    o.UseSqlite($"Data Source={Path.Combine(fiveWhyKlasoru, "5-why.db")}"));
// İsteğe bağlı Copilot Studio ajanı (Direct Line; ayarlar: FiveWhy:Copilot, gizli anahtar user-secrets / ortam değişkeninde)
builder.Services.AddHttpClient(CopilotAjanIstemcisi.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        DefaultProxyCredentials = CredentialCache.DefaultCredentials
    });
builder.Services.AddSingleton<CopilotAjanIstemcisi>();
builder.Services.AddSingleton<FiixKodServisi>();   // Fiix problem / neden / aksiyon kod listeleri (yalnız okuma)
builder.Services.AddSingleton<FiixAnalizYazici>();  // tamamlanan analizi Fiix iş emrine yazar (dolu alanlara dokunmaz)
builder.Services.AddSingleton<FiveWhyServisi>();
builder.Services.AddHostedService<FiveWhyTarayici>();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = (ctx, ct) =>
    {
        ctx.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        return new ValueTask(ctx.HttpContext.Response.WriteAsync(
            "{\"ok\":false,\"mesaj\":\"Kısa sürede çok fazla bildirim gönderildi. Birkaç dakika sonra tekrar deneyin.\"}", ct));
    };
    o.AddPolicy(HavaKacakEndpoints.HizSiniriPolitikasi, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(10) }));
});

// ---------- BY Olumsuzluk Takip modülü ----------
// Orijinal uygulamanın servisleri (veri: appsettings → BYTakip:VeriKlasoru). Outlook ve klasör izleyicisi ayarlardan
// kapalıdır; veri Fiix API'den FiixBySenkronServisi ile gelir.
builder.Services.AddBYTakip(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddSingleton<FiixBanburyKaynagi>();
builder.Services.AddSingleton<FiixBySenkronServisi>();
builder.Services.AddSingleton<FiixIsEmriKapatici>();
builder.Services.AddSingleton<ByYanlisTipServisi>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FiixBySenkronServisi>());

var app = builder.Build();

// BY Takip ekranları Türkçe sayı/tarih biçimi kullanır
var tr = CultureInfo.GetCultureInfo("tr-TR");
CultureInfo.DefaultThreadCurrentCulture = tr;
CultureInfo.DefaultThreadCurrentUICulture = tr;

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRequestLocalization("tr-TR");
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();
app.MapHubEndpoints();
app.MapHavaKacakEndpoints();
app.MapIsEmriEndpoints();

await DbSeeder.InitializeAsync(app.Services, app.Configuration);
await app.Services.VeritabaniHazirlaAsync(); // BY Takip veritabanı: oluştur / şemayı yükselt (veriyi korur)
// 5 Why Analiz veritabanı (ayrı SQLite dosyası)
await using (var fiveWhyDb = await app.Services.GetRequiredService<IDbContextFactory<FiveWhyDbContext>>().CreateDbContextAsync())
    await FiveWhySemasi.GuncelleAsync(fiveWhyDb);   // yoksa oluştur, eksik sütunları ekle

app.Run();

using System.Security.Claims;
using BakimHub.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services;

/// <summary>Bir kullanıcı tipi ve açık olan modülleri (Hub uygulamaları).</summary>
public sealed record KullaniciTipi(
    string Id,
    string Ad,
    bool Yonetici,
    int Sira,
    IReadOnlySet<int> UygulamaIdleri,
    int KullaniciSayisi,
    IReadOnlySet<string> Yetkiler,
    IReadOnlySet<string> AnalizKisimlari)
{
    /// <summary>Tip adından disiplin: "… Mekanik …" → Mekanik, "… Elektronik …" → Elektronik, yoksa null (hepsi).</summary>
    public string? Disiplin =>
        Ad.Contains("Mekanik", StringComparison.OrdinalIgnoreCase) ? "Mekanik"
        : Ad.Contains("Elektronik", StringComparison.OrdinalIgnoreCase) || Ad.Contains("Elektrik", StringComparison.OrdinalIgnoreCase) ? "Elektronik"
        : null;
}

/// <summary>
/// Kullanıcının hangi kısımların 5 Why analizlerini göreceği. Yöneticiler hepsini görür; diğerleri tiplerindeki
/// "5 Why analizi kısımları"nı, tip adındaki disipline (Mekanik / Elektronik) göre. Disiplini "Genel" olan analizler
/// kısmın tüm yöneticilerine düşer.
/// </summary>
public sealed record AnalizKapsami(bool Hepsi, IReadOnlyList<(string Kisim, string? Disiplin)> Kisimlar)
{
    public static readonly AnalizKapsami Yok = new(false, Array.Empty<(string, string?)>());
    public bool Bos => !Hepsi && Kisimlar.Count == 0;

    public bool Gorur(string? kisim, string? disiplin)
    {
        if (Hepsi) return true;
        if (string.IsNullOrEmpty(kisim)) return false;
        return Kisimlar.Any(k => string.Equals(k.Kisim, kisim, StringComparison.OrdinalIgnoreCase)
                                 && (k.Disiplin is null || disiplin is null or "Genel"
                                     || string.Equals(k.Disiplin, disiplin, StringComparison.OrdinalIgnoreCase)));
    }
}

/// <summary>
/// Kullanıcı tipleri (Yönetici, BY Mekanik Yönetici, …) ve tiplere göre modül yetkileri.
///
/// Veritabanı şeması değişmesin diye tipler ASP.NET Identity rolleri olarak tutulur:
/// - AspNetRoles: tip (ad)
/// - AspNetRoleClaims: "hub:kullanici-tipi" işareti, "hub:yonetici", "hub:sira" ve açık her modül için "hub:uygulama" = uygulama id
/// - AspNetUserRoles: kullanıcının tipi (en fazla bir tip)
///
/// Kullanıcının erişebildiği modüller = tipinin modülleri ∪ kullanıcıya ayrıca verilen ek yetkiler (UserAppMappings).
/// "Yönetici" tipindeki kullanıcılar ayrıca Admin rolünü alır: yönetim paneli (kullanıcılar, tipler, uygulamalar) açılır.
/// </summary>
public sealed class KullaniciTipiServisi(IServiceScopeFactory scopeFactory, HubEvents events)
{
    public const string TipIsareti = "hub:kullanici-tipi";
    public const string YoneticiIsareti = "hub:yonetici";
    public const string SiraIsareti = "hub:sira";
    public const string UygulamaIsareti = "hub:uygulama";
    /// <summary>Tipe verilen işlem yetkisi (değer: yetki adı).</summary>
    public const string YetkiIsareti = "hub:yetki";
    /// <summary>Tek seferlik kurulum adımlarının işareti (Yönetici tipinde tutulur).</summary>
    public const string KurulumIsareti = "hub:kurulum";

    /// <summary>Tipin 5 Why analizlerini aldığı kısım (değer: Hub kısım adı, ör. "Konfeksiyon").</summary>
    public const string AnalizKisimIsareti = "hub:analiz-kisim";

    /// <summary>BY Olumsuzluk Takip'te olumsuzluğu tamamlama (ve bağlı Fiix iş emirlerini kapatma). Yöneticiler her zaman yapabilir.</summary>
    public const string ByTamamlamaYetkisi = "by-tamamla";

    /// <summary>Yönetim panelinde tiplere verilebilen işlem yetkileri (ad, açıklama).</summary>
    public static readonly (string Kod, string Ad, string Aciklama)[] IslemYetkileri =
    {
        (ByTamamlamaYetkisi, "BY tamamlama", "BY olumsuzluğunu tamamlar, bağlı Fiix iş emirlerini kapatır")
    };

    public const string YoneticiTipAdi = "Yönetici";

    /// <summary>İlk kurulumda oluşturulan tipler (sırasıyla).</summary>
    public static readonly string[] VarsayilanTipler =
    {
        YoneticiTipAdi,
        "BY Mekanik Yönetici", "BY Elektronik Yönetici",
        "Sıcak YM Mekanik Yönetici", "Sıcak YM Elektronik Yönetici",
        "Konfeksiyon Mekanik Yönetici", "Konfeksiyon Elektronik Yönetici",
        "Pişirme Mekanik Yönetici", "Pişirme Elektronik Yönetici",
        "Finitura Mekanik Yönetici", "Finitura Elektronik Yönetici"
    };

    // =====================================================================
    // Okuma
    // =====================================================================

    public async Task<List<KullaniciTipi>> TipleriGetirAsync()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        return await TipleriGetirAsync(db);
    }

    public static async Task<List<KullaniciTipi>> TipleriGetirAsync(HubDbContext db)
    {
        var tipIdleri = await db.RoleClaims.AsNoTracking()
            .Where(c => c.ClaimType == TipIsareti).Select(c => c.RoleId).Distinct().ToListAsync();
        if (tipIdleri.Count == 0) return new();

        var roller = await db.Roles.AsNoTracking().Where(r => tipIdleri.Contains(r.Id)).ToListAsync();
        var claimler = await db.RoleClaims.AsNoTracking().Where(c => tipIdleri.Contains(c.RoleId)).ToListAsync();
        var sayilar = await (from ur in db.UserRoles
                             join u in db.Users on ur.UserId equals u.Id
                             where tipIdleri.Contains(ur.RoleId)
                             group ur by ur.RoleId into g
                             select new { g.Key, Sayi = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Sayi);

        return roller.Select(r =>
        {
            var c = claimler.Where(x => x.RoleId == r.Id).ToList();
            var sira = int.TryParse(c.FirstOrDefault(x => x.ClaimType == SiraIsareti)?.ClaimValue, out var s) ? s : 999;
            var uygulamalar = c.Where(x => x.ClaimType == UygulamaIsareti)
                .Select(x => int.TryParse(x.ClaimValue, out var id) ? id : 0).Where(id => id > 0).ToHashSet();
            var yetkiler = c.Where(x => x.ClaimType == YetkiIsareti && x.ClaimValue is not null)
                .Select(x => x.ClaimValue!).ToHashSet();
            var analiz = c.Where(x => x.ClaimType == AnalizKisimIsareti && x.ClaimValue is not null)
                .Select(x => x.ClaimValue!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new KullaniciTipi(r.Id, r.Name ?? "", c.Any(x => x.ClaimType == YoneticiIsareti), sira,
                uygulamalar, sayilar.GetValueOrDefault(r.Id), yetkiler, analiz);
        })
        .OrderBy(t => t.Sira).ThenBy(t => t.Ad, StringComparer.Create(new System.Globalization.CultureInfo("tr-TR"), true))
        .ToList();
    }

    /// <summary>Kullanıcının erişebildiği uygulama id'leri: tipinin modülleri ∪ ek yetkileri.</summary>
    public static async Task<HashSet<int>> ErisimliUygulamaIdleriAsync(HubDbContext db, string userId)
    {
        var ek = await db.UserAppMappings.AsNoTracking()
            .Where(m => m.UserId == userId && m.IsEnabled).Select(m => m.ApplicationId).ToListAsync();

        var tiptenGelen = await (from ur in db.UserRoles
                                 join rc in db.RoleClaims on ur.RoleId equals rc.RoleId
                                 where ur.UserId == userId && rc.ClaimType == UygulamaIsareti
                                 select rc.ClaimValue).ToListAsync();

        var sonuc = ek.ToHashSet();
        foreach (var v in tiptenGelen)
            if (int.TryParse(v, out var id)) sonuc.Add(id);
        return sonuc;
    }

    /// <summary>Kullanıcının tipinden gelen uygulama id'leri ve tip adı (tipi yoksa boş).</summary>
    public static async Task<(HashSet<int> Idler, string? TipAdi)> TiptenGelenlerAsync(HubDbContext db, string userId)
    {
        var rolIdleri = await db.UserRoles.AsNoTracking().Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToListAsync();
        var tip = (await TipleriGetirAsync(db)).FirstOrDefault(t => rolIdleri.Contains(t.Id));
        return tip is null ? (new HashSet<int>(), null) : (tip.UygulamaIdleri.ToHashSet(), tip.Ad);
    }

    /// <summary>Tüm kullanıcıların erişebildiği uygulama id'leri (sayımlar için).</summary>
    public static async Task<Dictionary<string, HashSet<int>>> TumErisimlerAsync(HubDbContext db)
    {
        var sonuc = new Dictionary<string, HashSet<int>>();
        HashSet<int> Kume(string id) => sonuc.TryGetValue(id, out var k) ? k : sonuc[id] = new HashSet<int>();

        foreach (var m in await db.UserAppMappings.AsNoTracking().Where(m => m.IsEnabled)
                     .Select(m => new { m.UserId, m.ApplicationId }).ToListAsync())
            Kume(m.UserId).Add(m.ApplicationId);

        var tiptenGelen = await (from ur in db.UserRoles
                                 join rc in db.RoleClaims on ur.RoleId equals rc.RoleId
                                 where rc.ClaimType == UygulamaIsareti
                                 select new { ur.UserId, rc.ClaimValue }).ToListAsync();
        foreach (var t in tiptenGelen)
            if (int.TryParse(t.ClaimValue, out var id)) Kume(t.UserId).Add(id);

        return sonuc;
    }

    /// <summary>Kullanıcının bu işlem yetkisi var mı? Yöneticiler (Admin rolü) her zaman; diğerleri tiplerinden.</summary>
    public async Task<bool> YetkiVarMiAsync(ClaimsPrincipal user, string yetki)
    {
        if (user.Identity?.IsAuthenticated != true) return false;
        if (user.IsInRole(Roles.Admin)) return true;
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return false;

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        return await (from ur in db.UserRoles
                      join rc in db.RoleClaims on ur.RoleId equals rc.RoleId
                      where ur.UserId == userId && rc.ClaimType == YetkiIsareti && rc.ClaimValue == yetki
                      select rc.Id).AnyAsync();
    }

    /// <summary>Kullanıcının 5 Why analizi kapsamı (hangi kısımların analizlerini görür).</summary>
    public async Task<AnalizKapsami> AnalizKapsamiAsync(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return AnalizKapsami.Yok;
        if (user.IsInRole(Roles.Admin)) return new AnalizKapsami(true, Array.Empty<(string, string?)>());
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return AnalizKapsami.Yok;

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        var rolIdleri = await db.UserRoles.AsNoTracking().Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToListAsync();
        var tipler = (await TipleriGetirAsync(db)).Where(t => rolIdleri.Contains(t.Id)).ToList();
        var kisimlar = tipler.SelectMany(t => t.AnalizKisimlari.Select(k => (k, t.Disiplin))).Distinct().ToList();
        return new AnalizKapsami(false, kisimlar);
    }

    // =====================================================================
    // Değiştirme (yalnızca yönetim panelinden: Admin rolü)
    // =====================================================================

    /// <summary>Tipin 5 Why analizlerini aldığı kısımları ayarlar (Hub kısım adları).</summary>
    public async Task AnalizKisimlariAyarlaAsync(string tipId, IEnumerable<string> kisimlar)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        await TipVarMiAsync(db, tipId);
        var istenen = kisimlar.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mevcut = await db.RoleClaims.Where(c => c.RoleId == tipId && c.ClaimType == AnalizKisimIsareti).ToListAsync();
        db.RoleClaims.RemoveRange(mevcut.Where(c => !istenen.Contains(c.ClaimValue ?? "")));
        foreach (var k in istenen.Where(k => !mevcut.Any(c => string.Equals(c.ClaimValue, k, StringComparison.OrdinalIgnoreCase))))
            db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = tipId, ClaimType = AnalizKisimIsareti, ClaimValue = k });
        await db.SaveChangesAsync();
        await events.RaiseAppsChangedAsync();
    }

    /// <summary>Tipe bir işlem yetkisi verir ya da kaldırır (ör. BY tamamlama).</summary>
    public async Task YetkiAyarlaAsync(string tipId, string yetki, bool acik)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        await TipVarMiAsync(db, tipId);

        var mevcut = await db.RoleClaims.Where(c => c.RoleId == tipId && c.ClaimType == YetkiIsareti && c.ClaimValue == yetki)
            .ToListAsync();
        if (acik && mevcut.Count == 0)
            db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = tipId, ClaimType = YetkiIsareti, ClaimValue = yetki });
        else if (!acik && mevcut.Count > 0)
            db.RoleClaims.RemoveRange(mevcut);
        else return;
        await db.SaveChangesAsync();
    }

    /// <summary>Tipte bir modülü açar ya da kapatır. Açık oturumların menüsü hemen yenilenir.</summary>
    public async Task ModulAyarlaAsync(string tipId, int uygulamaId, bool acik)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        await TipVarMiAsync(db, tipId);

        var deger = uygulamaId.ToString();
        var mevcut = await db.RoleClaims.Where(c => c.RoleId == tipId && c.ClaimType == UygulamaIsareti && c.ClaimValue == deger)
            .ToListAsync();
        if (acik && mevcut.Count == 0)
            db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = tipId, ClaimType = UygulamaIsareti, ClaimValue = deger });
        else if (!acik && mevcut.Count > 0)
            db.RoleClaims.RemoveRange(mevcut);
        else return;

        await db.SaveChangesAsync();
        await events.RaiseAppsChangedAsync();
    }

    public async Task<KullaniciTipi> EkleAsync(string ad)
    {
        ad = AdKontrol(ad);
        await using var scope = scopeFactory.CreateAsyncScope();
        var rm = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();

        if (await rm.RoleExistsAsync(ad))
            throw new InvalidOperationException($"'{ad}' adında bir tip ya da rol zaten var.");

        var sira = (await TipleriGetirAsync(db)).Select(t => t.Sira).DefaultIfEmpty(0).Max() + 1;
        var rol = new IdentityRole(ad);
        Basarili(await rm.CreateAsync(rol));
        Basarili(await rm.AddClaimAsync(rol, new(TipIsareti, "1")));
        Basarili(await rm.AddClaimAsync(rol, new(SiraIsareti, sira.ToString())));
        return (await TipleriGetirAsync(db)).First(t => t.Id == rol.Id);
    }

    public async Task AdDegistirAsync(string tipId, string yeniAd)
    {
        yeniAd = AdKontrol(yeniAd);
        await using var scope = scopeFactory.CreateAsyncScope();
        var rm = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        await TipVarMiAsync(db, tipId);

        var rol = await rm.FindByIdAsync(tipId) ?? throw new InvalidOperationException("Tip bulunamadı.");
        if (string.Equals(rol.Name, yeniAd, StringComparison.Ordinal)) return;
        var ayni = await rm.FindByNameAsync(yeniAd);
        if (ayni is not null && ayni.Id != tipId)
            throw new InvalidOperationException($"'{yeniAd}' adında bir tip ya da rol zaten var.");
        Basarili(await rm.SetRoleNameAsync(rol, yeniAd));
        Basarili(await rm.UpdateAsync(rol));
        await events.RaiseAppsChangedAsync();
    }

    /// <summary>Tipi siler. Yönetici tipi ve kullanıcısı olan tipler silinemez.</summary>
    public async Task SilAsync(string tipId)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var rm = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();

        var tip = (await TipleriGetirAsync(db)).FirstOrDefault(t => t.Id == tipId)
                  ?? throw new InvalidOperationException("Tip bulunamadı.");
        if (tip.Yonetici)
            throw new InvalidOperationException("Yönetici tipi silinemez.");
        if (tip.KullaniciSayisi > 0)
            throw new InvalidOperationException($"Bu tipte {tip.KullaniciSayisi} kullanıcı var; önce kullanıcıların tipini değiştirin.");

        var rol = await rm.FindByIdAsync(tipId);
        if (rol is not null) Basarili(await rm.DeleteAsync(rol)); // rol claim'leri cascade ile silinir
        await events.RaiseAppsChangedAsync();
    }

    // =====================================================================
    // İlk kurulum
    // =====================================================================

    /// <summary>
    /// Varsayılan tipleri oluşturur (yalnız ilk kez: var olan tipe ve modüllerine dokunulmaz) ve tipi olmayan
    /// mevcut yöneticileri (Admin rolü) "Yönetici" tipine alır.
    /// Yeni oluşturulan tiplerin başlangıç modülleri: Yönetici → hepsi; diğerleri → Hava Kaçak, Fiix İş Emri,
    /// Fiix CMMS; BY tipleri ayrıca BY Olumsuzluk Takip. Yönetim panelinden değiştirilir.
    /// </summary>
    public static async Task KurAsync(IServiceProvider sp, HubDbContext db, ILogger logger)
    {
        var rm = sp.GetRequiredService<RoleManager<IdentityRole>>();
        var um = sp.GetRequiredService<UserManager<AppUser>>();

        var uygulamalar = await db.Applications.AsNoTracking().ToListAsync();
        int[] Idler(params string[] adlar) => uygulamalar
            .Where(a => adlar.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).Select(a => a.Id).ToArray();
        var ortak = Idler("Hava Kaçak Bildirimi", "Fiix İş Emri", "Fiix CMMS");
        var by = Idler("BY Olumsuzluk Takip");

        var mevcutTipler = await TipleriGetirAsync(db);
        for (var i = 0; i < VarsayilanTipler.Length; i++)
        {
            var ad = VarsayilanTipler[i];
            if (mevcutTipler.Any(t => string.Equals(t.Ad, ad, StringComparison.OrdinalIgnoreCase))) continue;
            if (await rm.RoleExistsAsync(ad)) continue; // aynı adlı başka bir rol var: dokunma

            var yonetici = ad == YoneticiTipAdi;
            var rol = new IdentityRole(ad);
            if (!(await rm.CreateAsync(rol)).Succeeded) continue;
            await rm.AddClaimAsync(rol, new(TipIsareti, "1"));
            await rm.AddClaimAsync(rol, new(SiraIsareti, i.ToString()));
            if (yonetici) await rm.AddClaimAsync(rol, new(YoneticiIsareti, "1"));

            var moduller = yonetici ? uygulamalar.Select(a => a.Id).ToArray()
                         : ad.StartsWith("BY ", StringComparison.Ordinal) ? ortak.Concat(by).ToArray()
                         : ortak;
            foreach (var id in moduller)
                await rm.AddClaimAsync(rol, new(UygulamaIsareti, id.ToString()));
            logger.LogInformation("Kullanıcı tipi oluşturuldu: {Tip} ({Sayi} modül)", ad, moduller.Length);
        }

        // Tipi olmayan yöneticileri "Yönetici" tipine al (önceki sürümde yalnız Admin rolü vardı).
        var tipler = await TipleriGetirAsync(db);
        var yoneticiTipi = tipler.FirstOrDefault(t => t.Yonetici);
        if (yoneticiTipi is null) return;

        // Tek seferlik: "BY …" tiplerine BY tamamlama yetkisi (sonra yönetim panelinden değiştirilir; tekrar eklenmez)
        const string byKurulum = "by-tamamla-v1";
        if (!await db.RoleClaims.AnyAsync(c => c.ClaimType == KurulumIsareti && c.ClaimValue == byKurulum))
        {
            foreach (var t in tipler.Where(t => t.Ad.StartsWith("BY ", StringComparison.OrdinalIgnoreCase)
                                                && !t.Yetkiler.Contains(ByTamamlamaYetkisi)))
                db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = t.Id, ClaimType = YetkiIsareti, ClaimValue = ByTamamlamaYetkisi });
            db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = yoneticiTipi.Id, ClaimType = KurulumIsareti, ClaimValue = byKurulum });
            await db.SaveChangesAsync();
            logger.LogInformation("BY tamamlama yetkisi BY tiplerine verildi.");
        }

        // Tek seferlik: tiplere 5 Why analizi kısımları (ad başından) ve 5 Why Analiz modülü (işaret adı eski kaldı, yeniden çalışmasın)
        const string analizKurulum = "ariza-analiz-v1";
        if (!await db.RoleClaims.AnyAsync(c => c.ClaimType == KurulumIsareti && c.ClaimValue == analizKurulum))
        {
            var modul = await db.Applications.AsNoTracking().FirstOrDefaultAsync(a => a.Url == BakimHub.Web.Services.FiveWhy.FiveWhyServisi.ModulAdresi);
            var eslesme = new (string Onek, string Kisim)[]
            {
                ("BY ", "Banbury"), ("Sıcak YM", "Sıcak YM"), ("Soğuk YM", "Soğuk YM"), ("Konfeksiyon", "Konfeksiyon"),
                ("Pişirme", "Pişirme"), ("Finitura", "Finitura")
            };
            foreach (var t in tipler.Where(t => !t.Yonetici))
            {
                var kisim = eslesme.FirstOrDefault(e => t.Ad.StartsWith(e.Onek, StringComparison.OrdinalIgnoreCase)).Kisim;
                if (kisim is null) continue;
                if (!t.AnalizKisimlari.Contains(kisim))
                    db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = t.Id, ClaimType = AnalizKisimIsareti, ClaimValue = kisim });
                if (modul is not null && !t.UygulamaIdleri.Contains(modul.Id))
                    db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = t.Id, ClaimType = UygulamaIsareti, ClaimValue = modul.Id.ToString() });
            }
            if (modul is not null && !yoneticiTipi.UygulamaIdleri.Contains(modul.Id))
                db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = yoneticiTipi.Id, ClaimType = UygulamaIsareti, ClaimValue = modul.Id.ToString() });
            db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = yoneticiTipi.Id, ClaimType = KurulumIsareti, ClaimValue = analizKurulum });
            await db.SaveChangesAsync();
            logger.LogInformation("5 Why analizi kısımları kullanıcı tiplerine atandı.");
        }
        var tipIdleri = tipler.Select(t => t.Id).ToHashSet();
        foreach (var admin in await um.GetUsersInRoleAsync(Roles.Admin))
        {
            var tipiVar = await db.UserRoles.AnyAsync(ur => ur.UserId == admin.Id && tipIdleri.Contains(ur.RoleId));
            if (tipiVar) continue;
            await um.AddToRoleAsync(admin, yoneticiTipi.Ad);
            logger.LogInformation("{User} kullanıcısı Yönetici tipine alındı.", admin.UserName);
        }
    }

    // =====================================================================

    private static async Task TipVarMiAsync(HubDbContext db, string tipId)
    {
        if (!await db.RoleClaims.AnyAsync(c => c.RoleId == tipId && c.ClaimType == TipIsareti))
            throw new InvalidOperationException("Tip bulunamadı.");
    }

    private static string AdKontrol(string ad)
    {
        ad = (ad ?? "").Trim();
        if (ad.Length < 2) throw new InvalidOperationException("Tip adı en az 2 karakter olmalı.");
        if (ad.Length > 100) throw new InvalidOperationException("Tip adı en fazla 100 karakter olabilir.");
        if (string.Equals(ad, Roles.Admin, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ad, Roles.User, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Bu ad sistem tarafından kullanılıyor.");
        return ad;
    }

    private static void Basarili(IdentityResult r)
    {
        if (!r.Succeeded)
            throw new InvalidOperationException(string.Join(" ", r.Errors.Select(IdentityErrorText.Translate)));
    }
}

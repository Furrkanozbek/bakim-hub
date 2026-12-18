using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace BakimHub.Web.Data;

/// <summary>Hub kullanıcısı (ASP.NET Core Identity tablosu: AspNetUsers).</summary>
public class AppUser : IdentityUser
{
    [MaxLength(150)]
    public string FullName { get; set; } = "";

    [MaxLength(100)]
    public string? Department { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? LastLoginAt { get; set; }

    public List<UserAppMapping> AppMappings { get; set; } = new();
}

/// <summary>Hub'a tanımlı alt uygulama (Admin panelinden kodsuz eklenir).</summary>
public class HubApplication
{
    public int Id { get; set; }

    [MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }

    [MaxLength(500)]
    public string Url { get; set; } = "";

    /// <summary>IconCatalog içindeki anahtar (ör. "Speed", "Build").</summary>
    [MaxLength(50)]
    public string Icon { get; set; } = "Apps";

    public IntegrationType IntegrationType { get; set; } = IntegrationType.DirectLink;

    public OpenMode OpenMode { get; set; } = OpenMode.Embedded;

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }

    public List<UserAppMapping> UserMappings { get; set; } = new();

    /// <summary>Bu entegrasyon tipinde kullanıcıya ait harici kimlik bilgisi saklanır mı?</summary>
    public bool RequiresCredentials => IntegrationType == IntegrationType.CredentialInjection;
}

/// <summary>Kullanıcı ↔ uygulama yetkisi ve (gerekirse) şifrelenmiş harici kimlik bilgisi.</summary>
public class UserAppMapping
{
    public int Id { get; set; }

    [MaxLength(450)]
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }

    public int ApplicationId { get; set; }
    public HubApplication? Application { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>Hedef sistemdeki kullanıcı adı (ör. Fiix kullanıcı adı).</summary>
    [MaxLength(200)]
    public string? ExternalUserName { get; set; }

    /// <summary>Data Protection API ile şifrelenmiş parola / token. Asla düz metin değildir.</summary>
    public string? ProtectedSecret { get; set; }

    public DateTime? CredentialUpdatedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }
}

/// <summary>Giriş, çıkış, uygulama geçişi ve yönetim işlemlerinin denetim kaydı.</summary>
public class AuditLog
{
    public long Id { get; set; }

    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    [MaxLength(450)]
    public string? UserId { get; set; }

    [MaxLength(256)]
    public string? UserName { get; set; }

    public AuditAction Action { get; set; }

    public bool Success { get; set; } = true;

    public int? ApplicationId { get; set; }

    [MaxLength(2000)]
    public string? Details { get; set; }

    [MaxLength(64)]
    public string? IpAddress { get; set; }

    [MaxLength(512)]
    public string? UserAgent { get; set; }
}

/// <summary>Fiix CMMS API bağlantı ayarları (tek satır). Secret Key şifreli saklanır.</summary>
public class FiixConnection
{
    public int Id { get; set; }

    [MaxLength(300)]
    public string BaseUrl { get; set; } = "https://prometeontr1.macmms.com";

    [MaxLength(200)]
    public string AppKey { get; set; } = "";

    [MaxLength(200)]
    public string AccessKey { get; set; } = "";

    /// <summary>Data Protection API ile şifrelenmiş Secret Key.</summary>
    public string? ProtectedSecret { get; set; }

    public bool IsEnabled { get; set; } = true;

    public DateTime? UpdatedAt { get; set; }

    [MaxLength(256)]
    public string? UpdatedBy { get; set; }

    public DateTime? LastTestAt { get; set; }

    public bool? LastTestOk { get; set; }

    [MaxLength(2000)]
    public string? LastTestSummary { get; set; }
}

/// <summary>Hava kaçak bildirim formunun ayarları (tek satır). Fiix kimlikleri Fiix'teki kayıtların id'leridir.</summary>
public class HavaKacakAyari
{
    public int Id { get; set; }

    /// <summary>Kapalıysa QR formu bildirim kabul etmez.</summary>
    public bool Aktif { get; set; } = true;

    /// <summary>İş emrinin bakım tipi (boşsa "Düzeltici Bakım" / "Corrective" adlı tip otomatik bulunur).</summary>
    public long? BakimTipiId { get; set; }

    /// <summary>Yeni iş emrinin durumu (boşsa "Requested/Talep" ya da "Open/Açık" adlı durum otomatik bulunur).</summary>
    public long? DurumId { get; set; }

    /// <summary>Kaçak şiddetine göre Fiix önceliği (boşsa öncelik gönderilmez).</summary>
    public long? OncelikKucukId { get; set; }
    public long? OncelikOrtaId { get; set; }
    public long? OncelikBuyukId { get; set; }

    /// <summary>Formda seçilebilecek Fiix varlık kategorileri (virgülle ayrılmış id; alt kategoriler dahil). Boşsa lokasyon + ekipman kategorileri otomatik seçilir.</summary>
    [MaxLength(1000)]
    public string? KategoriIdleri { get; set; }

    /// <summary>Açıksa formu yalnızca Hub'a giriş yapmış kullanıcılar gönderebilir.</summary>
    public bool GirisZorunlu { get; set; }

    /// <summary>Günlük en fazla bildirim (Fiix API kotasını korumak için; her bildirim ~3 API çağrısı).</summary>
    public int GunlukLimit { get; set; } = 100;

    /// <summary>QR kodlarına yazılacak, telefonların erişebildiği Hub adresi (ör. https://bakimhub.ptg.local).</summary>
    [MaxLength(300)]
    public string? GenelAdres { get; set; }

    public DateTime? UpdatedAt { get; set; }

    [MaxLength(256)]
    public string? UpdatedBy { get; set; }
}

/// <summary>QR formundan gelen hava kaçağı bildirimi ve Fiix'e aktarım durumu.</summary>
public class HavaKacakBildirimi
{
    public int Id { get; set; }

    public DateTime Zaman { get; set; } = DateTime.UtcNow;

    /// <summary>Formun her açılışında tarayıcının ürettiği anahtar: çift gönderimde aynı kayıt döner.</summary>
    [MaxLength(64)]
    public string? IstemciAnahtari { get; set; }

    /// <summary>Fiix Asset id (lokasyon, makine ya da alt ekipman).</summary>
    public long VarlikId { get; set; }

    [MaxLength(300)]
    public string VarlikAdi { get; set; } = "";

    [MaxLength(100)]
    public string? VarlikKodu { get; set; }

    [MaxLength(800)]
    public string? VarlikYolu { get; set; }

    public KacakSiddeti Siddet { get; set; }

    public KacakNoktasi KacakNoktasi { get; set; }

    [MaxLength(1000)]
    public string? Aciklama { get; set; }

    [MaxLength(150)]
    public string BildirenAdi { get; set; } = "";

    [MaxLength(50)]
    public string? BildirenTelefon { get; set; }

    [MaxLength(450)]
    public string? HubKullaniciId { get; set; }

    [MaxLength(256)]
    public string? HubKullaniciAdi { get; set; }

    [MaxLength(64)]
    public string? IpAdresi { get; set; }

    /// <summary>Form bir varlığın QR koduyla mı açıldı?</summary>
    public bool QrIleAcildi { get; set; }

    public int FotoSayisi { get; set; }

    public HavaKacakDurumu Durum { get; set; } = HavaKacakDurumu.Bekliyor;

    public long? FiixIsEmriId { get; set; }

    [MaxLength(50)]
    public string? FiixIsEmriKodu { get; set; }

    /// <summary>İş emrine varlık (WorkOrderAsset) bağlandı mı?</summary>
    public bool VarlikBaglandi { get; set; }

    /// <summary>Fotoğraflar Fiix'e (iş emri → Dosyalar) yüklendi mi?</summary>
    public bool FotolarYuklendi { get; set; }

    public int DenemeSayisi { get; set; }

    public DateTime? SonDenemeZamani { get; set; }

    [MaxLength(1000)]
    public string? HataMesaji { get; set; }
}

public enum KacakSiddeti
{
    /// <summary>Yakından / köpükle fark ediliyor.</summary>
    Kucuk = 0,
    /// <summary>Yakından duyuluyor.</summary>
    Orta = 1,
    /// <summary>Uzaktan duyuluyor veya hava akışı hissediliyor.</summary>
    Buyuk = 2
}

public enum KacakNoktasi
{
    Hortum = 0,
    RakorBaglanti = 1,
    Valf = 2,
    Silindir = 3,
    Sartlandirici = 4,
    BoruHatti = 5,
    Diger = 9
}

public enum HavaKacakDurumu
{
    /// <summary>Kaydedildi, Fiix'e henüz gönderilmedi.</summary>
    Bekliyor = 0,
    /// <summary>İş emri açıldı, varlık bağlandı, fotoğraflar yüklendi.</summary>
    Gonderildi = 1,
    /// <summary>İş emri açıldı ama varlık bağlama veya fotoğraf yükleme tamamlanamadı (tekrar denenir).</summary>
    KismenGonderildi = 2,
    /// <summary>İş emri açılamadı (tekrar denenir).</summary>
    Hata = 3
}

public enum IntegrationType
{
    /// <summary>SSO yok, sadece URL'ye yönlendirme.</summary>
    DirectLink = 0,
    /// <summary>İç .NET 8 uygulaması: kısa ömürlü, tek kullanımlık imzalı JWT (Faz 3).</summary>
    HubJwt = 1,
    /// <summary>İç uygulama: ortak domain cookie (Faz 3).</summary>
    SharedCookie = 2,
    /// <summary>Harici sistem: SSO / API token yönlendirmesi (Faz 4).</summary>
    ExternalSso = 3,
    /// <summary>Harici sistem: saklanan kimlik bilgisiyle otomatik giriş (Faz 4).</summary>
    CredentialInjection = 4,
    /// <summary>Hub'ın kendi içindeki modül (ör. /by). Sayfa doğrudan Hub içinde açılır, iframe kullanılmaz.</summary>
    HubModule = 5
}

public enum OpenMode
{
    /// <summary>Hub içinde, orta panelde (iframe).</summary>
    Embedded = 0,
    /// <summary>Yeni tarayıcı sekmesinde (X-Frame-Options / CSP engeli olan sistemler için).</summary>
    NewTab = 1
}

public enum AuditAction
{
    LoginSuccess = 0,
    LoginFailed = 1,
    LoginLockedOut = 2,
    Logout = 3,
    AppLaunch = 10,
    AppLaunchDenied = 11,
    UserCreated = 20,
    UserUpdated = 21,
    UserPasswordReset = 22,
    UserAccessChanged = 23,
    CredentialUpdated = 24,
    CredentialRemoved = 25,
    UserDeleted = 26,
    KullaniciTipiDegisti = 27,
    ApplicationCreated = 30,
    ApplicationUpdated = 31,
    ApplicationDeleted = 32,
    IntegrationSettingsUpdated = 40,
    IntegrationTested = 41,
    FiixWorkOrderUpdated = 42,
    ByKayitSilindi = 50,
    HavaKacakBildirildi = 60,
    FiixIsEmriAcildi = 70,
    FiveWhyAnaliziTamamlandi = 80
}

public static class Roles
{
    public const string Admin = "Admin";
    public const string User = "User";
}

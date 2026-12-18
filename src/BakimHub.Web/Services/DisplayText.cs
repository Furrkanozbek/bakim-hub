using BakimHub.Web.Data;

namespace BakimHub.Web.Services;

/// <summary>Enum'ların arayüzdeki Türkçe karşılıkları.</summary>
public static class DisplayText
{
    public static string Of(IntegrationType t) => t switch
    {
        IntegrationType.DirectLink => "Doğrudan bağlantı (SSO yok)",
        IntegrationType.HubJwt => "İç uygulama · Hub JWT",
        IntegrationType.SharedCookie => "İç uygulama · Paylaşılan cookie",
        IntegrationType.ExternalSso => "Harici · SSO / API token",
        IntegrationType.CredentialInjection => "Harici · Kayıtlı kimlikle otomatik giriş",
        IntegrationType.HubModule => "Hub modülü (Hub içinde sayfa)",
        _ => t.ToString()
    };

    public static string Of(OpenMode m) => m switch
    {
        OpenMode.Embedded => "Hub içinde (orta panel)",
        OpenMode.NewTab => "Yeni sekmede",
        _ => m.ToString()
    };

    public static string Of(AuditAction a) => a switch
    {
        AuditAction.LoginSuccess => "Giriş",
        AuditAction.LoginFailed => "Hatalı giriş",
        AuditAction.LoginLockedOut => "Hesap kilitlendi",
        AuditAction.Logout => "Çıkış",
        AuditAction.AppLaunch => "Uygulama açıldı",
        AuditAction.AppLaunchDenied => "Uygulama erişimi reddedildi",
        AuditAction.UserCreated => "Kullanıcı oluşturuldu",
        AuditAction.UserUpdated => "Kullanıcı güncellendi",
        AuditAction.UserPasswordReset => "Şifre sıfırlandı",
        AuditAction.UserAccessChanged => "Yetki değişti",
        AuditAction.CredentialUpdated => "Kimlik bilgisi kaydedildi",
        AuditAction.CredentialRemoved => "Kimlik bilgisi silindi",
        AuditAction.UserDeleted => "Kullanıcı silindi",
        AuditAction.KullaniciTipiDegisti => "Kullanıcı tipi değişti",
        AuditAction.ApplicationCreated => "Uygulama eklendi",
        AuditAction.ApplicationUpdated => "Uygulama güncellendi",
        AuditAction.ApplicationDeleted => "Uygulama silindi",
        AuditAction.IntegrationSettingsUpdated => "Entegrasyon ayarı değişti",
        AuditAction.IntegrationTested => "Entegrasyon testi",
        AuditAction.FiixWorkOrderUpdated => "Fiix iş emri güncellendi",
        AuditAction.ByKayitSilindi => "BY kaydı silindi",
        AuditAction.HavaKacakBildirildi => "Hava kaçağı bildirildi",
        AuditAction.FiixIsEmriAcildi => "Fiix iş emri açıldı",
        AuditAction.FiveWhyAnaliziTamamlandi => "5 Why analizi tamamlandı",
        _ => a.ToString()
    };

    public static string LocalTime(DateTime? utc)
        => utc is null ? "—" : DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}

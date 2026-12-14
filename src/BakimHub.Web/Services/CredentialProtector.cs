using Microsoft.AspNetCore.DataProtection;

namespace BakimHub.Web.Services;

/// <summary>
/// Harici sistem parolalarını .NET Data Protection API ile şifreler
/// (varsayılan algoritma: AES-256-CBC + HMACSHA256, anahtarlar DB'de ve periyodik yenilenir).
/// Her kullanıcı için ayrı bir "purpose" kullanılır; bir kullanıcının şifreli verisi başka bir kullanıcı
/// bağlamında çözülemez.
/// </summary>
public sealed class CredentialProtector(IDataProtectionProvider provider)
{
    private const string Purpose = "BakimHub.ExternalCredentials.v1";

    public string Protect(string userId, string plainText)
        => provider.CreateProtector(Purpose, userId).Protect(plainText);

    /// <summary>Faz 4 (otomatik giriş adaptörü) tarafından kullanılacak. UI'da asla gösterilmez.</summary>
    public string Unprotect(string userId, string protectedText)
        => provider.CreateProtector(Purpose, userId).Unprotect(protectedText);
}

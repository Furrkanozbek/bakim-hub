using Microsoft.AspNetCore.Identity;

namespace BakimHub.Web.Services;

/// <summary>Sık görülen Identity hata kodlarının Türkçe karşılıkları.</summary>
public static class IdentityErrorText
{
    public static string Translate(IdentityError e) => e.Code switch
    {
        "DuplicateUserName" => "Bu kullanıcı adı zaten kullanılıyor.",
        "InvalidUserName" => "Kullanıcı adı geçersiz karakter içeriyor.",
        "PasswordTooShort" => "Şifre en az 8 karakter olmalı.",
        "PasswordRequiresDigit" => "Şifre en az bir rakam içermeli.",
        "PasswordRequiresLower" => "Şifre en az bir küçük harf içermeli.",
        "PasswordRequiresUpper" => "Şifre en az bir büyük harf içermeli.",
        "PasswordRequiresNonAlphanumeric" => "Şifre en az bir özel karakter içermeli.",
        "InvalidToken" => "İşlem süresi doldu, tekrar deneyin.",
        _ => e.Description
    };
}

using Microsoft.AspNetCore.Identity;

namespace OptikSinav.Helpers;

/// <summary>Identity'nin hesap hatalarının Türkçesi. Şifre hataları zaten Türkçedir (PasswordRules).</summary>
public static class IdentityErrors
{
    public static string Translate(IdentityError e) => e.Code switch
    {
        "DuplicateUserName" => "Bu kullanıcı adı zaten kullanılıyor.",
        "DuplicateEmail" => "Bu e-posta adresi zaten kullanılıyor.",

        "InvalidUserName" => "Kullanıcı adı geçersiz karakter içeriyor.",
        "InvalidEmail" => "E-posta adresi geçersiz.",
        _ => e.Description
    };
}

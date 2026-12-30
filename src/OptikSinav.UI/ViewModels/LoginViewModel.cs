using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using OptikSinav.Helpers;

namespace OptikSinav.UI.ViewModels;

/// <summary>Login formu. Kurallar hem sunucu (ModelState) hem istemci (jquery-validation) tarafında uygulanır.</summary>
public class LoginViewModel
{
    [Required(ErrorMessage = "Kullanıcı adı veya e-posta zorunludur.")]
    [StringLength(256, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [Display(Name = "Kullanıcı Adı veya E-posta")]
    public string UserNameOrEmail { get; set; } = string.Empty;

    [Required(ErrorMessage = "Şifre zorunludur.")]
    [StringLength(128, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [DataType(DataType.Password)]
    [Display(Name = "Şifre")]
    public string Password { get; set; } = string.Empty;

    public string? ReturnUrl { get; set; }

    /// <summary>Önceki oturum, işlem yapılmadığı için kapandı.</summary>
    [BindNever]
    public bool SessionClosed { get; set; }
}

/// <summary>"Şifrenizi mi unuttunuz?" sayfası.</summary>
public class ForgotPasswordViewModel
{
    [Required(ErrorMessage = "Kullanıcı adınızı veya e-postanızı yazın.")]
    [StringLength(256, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [Display(Name = "Kullanıcı Adı veya E-posta")]
    public string Account { get; set; } = string.Empty;

    /// <summary>Bu sistemden e-posta gönderilebiliyor mu?</summary>
    [BindNever]
    public bool IsReady { get; set; }

    [BindNever]
    public bool IsSent { get; set; }

    /// <summary>Deneme paketi: e-posta gönderilmez, dosyaya yazılır.</summary>
    [BindNever]
    public bool IsTrial { get; set; }

    /// <summary>Dosyanın klasörü; yalnızca programın çalıştığı bilgisayarda gösterilir.</summary>
    [BindNever]
    public string? PickupFolder { get; set; }
}

/// <summary>E-postadaki bağlantıyla yeni şifre belirleme.</summary>
public class ResetPasswordViewModel
{
    /// <summary>Bağlantıdaki anahtar; bağlantı geçersizse boş.</summary>
    [Required(ErrorMessage = "Bağlantı geçersiz.")]
    [StringLength(100)]
    public string Token { get; set; } = string.Empty;

    [Required(ErrorMessage = "Yeni şifrenizi yazın.")]
    [StringLength(PasswordRules.MaxLength, MinimumLength = PasswordRules.MinLength, ErrorMessage = "Şifre en az {2}, en fazla {1} karakter olmalıdır.")]
    [DataType(DataType.Password)]
    [Display(Name = "Yeni Şifre")]
    public string NewPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Yeni şifrenizi bir kez daha yazın.")]
    [Compare(nameof(NewPassword), ErrorMessage = "İki yeni şifre birbirinin aynısı değil.")]
    [DataType(DataType.Password)]
    [Display(Name = "Yeni Şifre (tekrar)")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

/// <summary>Şifre yenileme bağlantılarını gönderen e-posta hesabı.</summary>
public class MailSettingsViewModel
{
    [Required(ErrorMessage = "Sunucu adresi zorunludur.")]
    [StringLength(200, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [Display(Name = "Giden posta sunucusu (SMTP)")]
    public string Host { get; set; } = "smtp.gmail.com";

    [Range(1, 65535, ErrorMessage = "Kapı {1}-{2} arasında olmalı.")]
    [Display(Name = "Kapı")]
    public int Port { get; set; } = 587;

    [Required(ErrorMessage = "E-posta adresi zorunludur.")]
    [EmailAddress(ErrorMessage = "Geçerli bir e-posta giriniz.")]
    [StringLength(256, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [Display(Name = "Gönderen e-posta adresi")]
    public string Account { get; set; } = string.Empty;

    /// <summary>Kayıtlı şifre sayfaya hiç yazılmaz.</summary>
    [StringLength(200, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [DataType(DataType.Password)]
    [Display(Name = "Uygulama şifresi")]
    public string? Password { get; set; }

    [Required(ErrorMessage = "Site adresi zorunludur.")]
    [StringLength(300, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [Display(Name = "Sitenin internet adresi")]
    public string SiteAddress { get; set; } = string.Empty;

    [BindNever]
    public bool IsSaved { get; set; }

    /// <summary>Doluysa e-postalar gönderilmez, bu klasöre yazılır.</summary>
    [BindNever]
    public string? PickupFolder { get; set; }
}

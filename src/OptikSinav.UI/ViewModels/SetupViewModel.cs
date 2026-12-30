using System.ComponentModel.DataAnnotations;
using OptikSinav.Helpers;

namespace OptikSinav.UI.ViewModels;

/// <summary>Masaüstü uygulamasının ilk açılışında oluşturulan yönetici hesabı.</summary>
public class SetupViewModel
{
    [Required(ErrorMessage = "Ad soyad zorunludur.")]
    [StringLength(100, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [Display(Name = "Ad Soyad")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Kullanıcı adı zorunludur.")]
    [StringLength(50, MinimumLength = 3, ErrorMessage = "Kullanıcı adı {2}-{1} karakter olmalıdır.")]
    [RegularExpression("^[a-zA-Z0-9._-]+$", ErrorMessage = "Kullanıcı adında yalnızca İngilizce harf, rakam ve . _ - kullanılabilir.")]
    [Display(Name = "Kullanıcı Adı")]
    public string UserName { get; set; } = string.Empty;

    [Required(ErrorMessage = "E-posta zorunludur.")]
    [EmailAddress(ErrorMessage = "E-posta adresi geçersiz.")]
    [StringLength(256, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [Display(Name = "E-posta")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Şifre zorunludur.")]
    [StringLength(PasswordRules.MaxLength, MinimumLength = PasswordRules.MinLength, ErrorMessage = "Şifre en az {2}, en fazla {1} karakter olmalıdır.")]
    [DataType(DataType.Password)]
    [Display(Name = "Şifre")]
    public string Password { get; set; } = string.Empty;

    [Compare(nameof(Password), ErrorMessage = "Şifreler aynı değil.")]
    [DataType(DataType.Password)]
    [Display(Name = "Şifre (tekrar)")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using OptikSinav.Entities;

namespace OptikSinav.BLL;

/// <summary>
/// E-posta kuralı: öğrenci hesabında boş kalabilir (öğrenci numarasıyla girer), diğer hesaplarda zorunludur. Yazıldıysa
/// geçerli olmalı ve başka hesapta bulunmamalıdır. Identity'nin RequireUniqueEmail ayarı boş e-postaya izin vermediği
/// için onun yerine kullanılır.
/// </summary>
public class AccountEmailValidator(IdentityErrorDescriber errors) : IUserValidator<ApplicationUser>
{
    public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        var email = await manager.GetEmailAsync(user);
        if (string.IsNullOrWhiteSpace(email))
            return user.StudentId is not null || user.Student is not null ? IdentityResult.Success : IdentityResult.Failed(errors.InvalidEmail(email));
        if (!new EmailAddressAttribute().IsValid(email)) return IdentityResult.Failed(errors.InvalidEmail(email));

        var owner = await manager.FindByEmailAsync(email);
        return owner is null || owner.Id == user.Id ? IdentityResult.Success : IdentityResult.Failed(errors.DuplicateEmail(email));
    }
}

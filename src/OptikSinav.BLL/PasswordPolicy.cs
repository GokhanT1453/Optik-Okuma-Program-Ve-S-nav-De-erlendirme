using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>
/// Hesaba verilen her şifrenin denetimi: <see cref="PasswordRules"/> ve son üç şifre. Identity, şifre hangi yoldan
/// değişirse değişsin bunu çağırır; kendi şifre kuralları yerine geçer.
/// </summary>
public class PasswordPolicy(ApplicationDbContext db) : IPasswordValidator<ApplicationUser>
{
    public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        password ??= "";
        var problems = PasswordRules.Problems(password, OwnerOf(user));
        if (problems.Count == 0 && await IsRecentAsync(manager, user, password))
            problems = [$"Bu şifre son {UsedPassword.Kept} şifrenizden biri. Daha önce kullanmadığınız bir şifre seçin."];
        return problems.Count == 0 ? IdentityResult.Success
            : IdentityResult.Failed([.. problems.Select(p => new IdentityError { Code = "PasswordRule", Description = p })]);
    }

    public static PasswordOwner OwnerOf(ApplicationUser user) => new(user.FullName, user.UserName, user.BirthYear);

    private async Task<bool> IsRecentAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string password)
    {
        var hashes = await db.PasswordHistory.Where(p => p.UserId == user.Id).OrderByDescending(p => p.Id).Take(UsedPassword.Kept).Select(p => p.PasswordHash).ToListAsync();
        if (user.PasswordHash is { } current && !hashes.Contains(current)) hashes.Add(current);
        return hashes.Any(h => manager.PasswordHasher.VerifyHashedPassword(user, h, password) != PasswordVerificationResult.Failed);
    }
}

using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Kullanıcının kendisi hakkında değiştirebildiği bilgiler.</summary>
public sealed record ProfileInput(string FullName, string UserName, string? Email, int? BirthYear = null);

/// <summary>
/// Kişinin kendi hesabı: bilgileri, şifresi, giriş kaydı ve masaüstü uygulamasının ilk yöneticisi. Oturum açma ve şifrenin
/// sorulması (çerez, token, hesap kilidi) web katmanındadır.
/// </summary>
public class AccountService(ApplicationDbContext db, UserManager<ApplicationUser> users, SessionService sessions, AuditService audit)
{
    /// <summary>Oturumdaki kullanıcı; hesabı silinmiş veya pasifse null.</summary>
    public async Task<ApplicationUser?> CurrentAsync(ClaimsPrincipal principal) => await users.GetUserAsync(principal) is { IsActive: true } user ? user : null;

    public async Task<string?> InstitutionNameAsync(ApplicationUser user) => (await db.Institutions.FindAsync(user.InstitutionId))?.Name;

    /// <param name="action">İşlem kaydındaki adı: "GirisYapildi" veya "MobilGirisYapildi".</param>
    public async Task RecordSignInAsync(ApplicationUser user, string action)
    {
        user.LastLoginAt = DateTime.UtcNow;
        await users.UpdateAsync(user);
        audit.Add(action, nameof(ApplicationUser), user.Id, user.UserName);
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Kendi bilgileri ve şifresi

    /// <summary>Kullanıcı adı veya e-posta değişiyor: bunlarla giriş yapıldığı için önce şimdiki şifre sorulur.</summary>
    public static bool ChangesSignIn(ApplicationUser user, ProfileInput input) => Clean(input) is var clean && (user.UserName != clean.UserName || user.Email != clean.Email);

    public async Task<SaveResult> UpdateProfileAsync(ApplicationUser user, ProfileInput input)
    {
        var (fullName, userName, email, birthYear) = Clean(input);
        var changes = new List<string>();
        void Compare(string label, string? old, string? now) { if (old != now) changes.Add($"{label}: {old ?? "-"} → {now ?? "-"}"); }
        Compare("kullanıcı adı", user.UserName, userName);
        Compare("e-posta", user.Email, email);
        Compare("ad soyad", user.FullName, fullName);
        if (user.BirthYear != birthYear) changes.Add("doğum yılı değişti"); // yılın kendisi kayda yazılmaz
        if (changes.Count == 0) return OperationResult.Ok("Değiştirilen bir bilgi yok.");

        var renamed = user.UserName != userName;
        (user.FullName, user.UserName, user.Email, user.BirthYear) = (fullName, userName, email, birthYear);
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded)
        {
            await db.Entry(user).ReloadAsync(); // kaydedilmeyen bilgiler sayfanın başında görünmesin
            return SaveResult.Invalid([.. result.Errors.Select(e =>
                new FieldError(e.Code.Contains("Email") ? nameof(input.Email) : nameof(input.UserName), IdentityErrors.Translate(e)))]);
        }

        audit.Add("HesapGuncellendi", nameof(ApplicationUser), user.Id, string.Join("; ", changes));
        await db.SaveChangesAsync();
        return OperationResult.Ok(renamed ? $"Bilgileriniz kaydedildi. Bundan sonra \"{userName}\" kullanıcı adıyla giriş yapın." : "Bilgileriniz kaydedildi.");
    }

    private static ProfileInput Clean(ProfileInput input) =>
        new(input.FullName.Trim(), input.UserName.Trim(), string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim(), input.BirthYear);

    /// <summary>Değişince kullanıcının diğer cihazlardaki oturumları hemen kapanır.</summary>
    /// <param name="keepSession">Açık kalacak oturum; null ise hepsi kapanır.</param>
    /// <returns>Yeni şifrenin hataları; değiştiyse boş.</returns>
    public async Task<IReadOnlyList<string>> ChangePasswordAsync(ApplicationUser user, string currentPassword, string newPassword, string? keepSession)
    {
        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!result.Succeeded) return [.. result.Errors.Select(IdentityErrors.Translate)];

        user.HasFirstPassword = false;
        audit.Add("SifreDegistirildi", nameof(ApplicationUser), user.Id, $"{user.UserName} kendi şifresini değiştirdi");
        await db.SaveChangesAsync();
        await sessions.EndAllAsync(user.Id, SessionEnd.SifreDegisti, keepSession);
        return [];
    }

    // ------------------------------------------------------------------ İlk yönetici

    public Task<bool> AnyAsync() => db.Users.AnyAsync();

    /// <returns>Oluşturulan hesap veya formda gösterilecek hatalar.</returns>
    public async Task<(ApplicationUser? User, IReadOnlyList<string> Problems)> CreateFirstAdminAsync(ProfileInput input, string password)
    {
        var (fullName, userName, email, _) = Clean(input);
        var user = new ApplicationUser { UserName = userName, Email = email, EmailConfirmed = true, FullName = fullName };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded) return (null, [.. result.Errors.Select(IdentityErrors.Translate)]);

        await users.AddToRoleAsync(user, AppRoles.Yonetici);
        audit.Add("IlkYoneticiOlusturuldu", nameof(ApplicationUser), user.Id, user.UserName);
        await db.SaveChangesAsync();
        return (user, []);
    }
}

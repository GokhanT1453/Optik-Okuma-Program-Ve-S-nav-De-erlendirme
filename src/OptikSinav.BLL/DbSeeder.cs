using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Sunucu açılırken bekleyen veritabanı güncellemelerinin ne yapılacağı.</summary>
public enum DatabaseUpgrade
{
    /// <summary>Uygulanmaz; güncellemeyi sunucuyu kuran kişi yapar.</summary>
    Manual,
    Automatic,

    /// <summary>Dolu veritabanının önce yedeği alınır.</summary>
    AutomaticWithBackup
}

/// <summary>appsettings.Development.json (deneme paketinde appsettings.Demo.json) → "SeedUsers" öğesi.</summary>
public class SeedUserOptions
{
    public string UserName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;

    /// <summary>Yalnızca Öğrenci rolünde.</summary>
    public string? StudentNumber { get; set; }

    /// <summary>Şifre geçicidir: hesabı ilk kullanan kendi şifresini belirler. Deneme paketindeki hesaplarda true.</summary>
    public bool MustChangePassword { get; set; }
}

/// <summary>
/// Açılışta rolleri oluşturur ve kurumdan önceki kayıtları kurumlara yerleştirir; demo kurumu, kullanıcıları ve dersini
/// yalnızca istenirse oluşturur. İdempotenttir.
/// </summary>
public static class DbSeeder
{
    public const string DemoInstitution = "Demo Üniversitesi";

    /// <param name="demoUsers">Oluşturulacak demo hesaplar; demo verisi istenmiyorsa null.</param>
    /// <param name="onlyInEmptyDatabase">Bir hesap bile varsa demo verisi eklenmez: kullanılan bir sisteme şifresi bilinen hesap girmesin.</param>
    public static async Task SeedAsync(IServiceProvider services, DatabaseUpgrade upgrade, IReadOnlyList<SeedUserOptions>? demoUsers, bool onlyInEmptyDatabase = false)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(DbSeeder));
        var db = sp.GetRequiredService<ApplicationDbContext>();

        if (upgrade == DatabaseUpgrade.Automatic) await db.Database.MigrateAsync();
        else if (upgrade == DatabaseUpgrade.AutomaticWithBackup) await DatabaseUpgrader.MigrateWithBackupAsync(db, logger);

        var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in AppRoles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole(role));
        }

        await InstitutionBackfill.RunAsync(db, logger);

        if (demoUsers is null || (onlyInEmptyDatabase && await db.Users.AnyAsync())) return;

        var userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var created = new List<ApplicationUser>();

        // Boş veritabanında demo yöneticilerin kurumu hazırdır. Kendi verisiyle çalışan geliştirici kurumunu ilk girişte seçer.
        var institution = await db.Institutions.OrderBy(i => i.Id).FirstOrDefaultAsync();
        if (institution is null && !await db.Users.AnyAsync())
        {
            db.Institutions.Add(institution = new Institution { Name = DemoInstitution });
            await db.SaveChangesAsync();
        }

        foreach (var seed in demoUsers)
        {
            var user = await userManager.FindByNameAsync(seed.UserName);
            if (user is null)
            {
                user = new ApplicationUser
                {
                    UserName = seed.UserName,
                    Email = seed.Email,
                    EmailConfirmed = true,
                    FullName = seed.FullName,
                    InstitutionId = institution?.Id,
                    HasFirstPassword = seed.MustChangePassword,
                    Student = seed.StudentNumber is null ? null
                        : await db.Students.FirstOrDefaultAsync(s => s.StudentNumber == seed.StudentNumber)
                          ?? new Student { StudentNumber = seed.StudentNumber, FullName = seed.FullName, InstitutionId = institution?.Id }
                };
                var result = await userManager.CreateAsync(user, seed.Password);
                if (!result.Succeeded)
                {
                    logger.LogWarning("Demo kullanıcı oluşturulamadı ({User}): {Errors}",
                        seed.UserName, string.Join("; ", result.Errors.Select(e => e.Description)));
                    continue;
                }
                await userManager.AddToRoleAsync(user, seed.Role);
            }
            created.Add(user);
        }

        // Demo ders: Yönetici dışındaki demo kullanıcılar bu derse atanır (ders bazlı yetki örneği); öğrenci listeye girer.
        if (!await db.Courses.AnyAsync())
        {
            var course = new Course
            {
                Code = "BIL101",
                Name = "Programlamaya Giriş",
                Term = "2026-2027 Güz",
                Description = "Demo ders",
                InstitutionId = institution?.Id
            };
            string? teacherId = null;
            foreach (var user in created)
                if (await userManager.IsInRoleAsync(user, AppRoles.OgretimElemani)) teacherId ??= user.Id;
            foreach (var user in created)
            {
                if (user.StudentId is { } studentId) course.Students.Add(new CourseStudent { StudentId = studentId, OwnerId = teacherId, Section = "A" });
                else if (!await userManager.IsInRoleAsync(user, AppRoles.Yonetici))
                    course.Assignments.Add(new CourseAssignment { UserId = user.Id });
            }
            db.Courses.Add(course);
            await db.SaveChangesAsync();
        }
    }
}

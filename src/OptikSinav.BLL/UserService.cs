using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Analysis;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Kullanıcı formunda girilenler. Şifre yoktur: sistem üretir, yönetici de seçemez.</summary>
/// <param name="StudentNumber">Yalnızca Öğrenci rolünde: hesap bu numaranın sonuçlarını görür.</param>
/// <param name="BirthYear">İsteğe bağlı; yalnızca şifre denetiminde kullanılır.</param>
/// <param name="CourseIds">Kullanıcının atandığı dersler; yalnızca derse atanabilen rollerde dikkate alınır.</param>
public sealed record UserInput(string FullName, string UserName, string? Email, string? StudentNumber, int? BirthYear, string Role,
    IReadOnlyList<int> CourseIds, bool IsActive);

public class UserListItem
{
    public ApplicationUser User { get; set; } = null!;
    public IList<string> Roles { get; set; } = [];
    public List<string> CourseCodes { get; set; } = [];
}

/// <summary>Düzenlenecek hesap.</summary>
/// <param name="OldRole">Hesabın, artık yeni hesaplara verilmeyen eski rolü; düzenlerken kalabilir.</param>
public sealed record UserDetails(ApplicationUser User, IList<string> Roles, List<int> CourseIds)
{
    public string Role => Roles.FirstOrDefault() ?? "";
    public string? OldRole => Roles.FirstOrDefault(r => !AppRoles.Assignable.Contains(r));
}

/// <summary>
/// Yöneticinin kendi kurumundaki hesapları yönetmesi: hesap, rol ve ders atamaları. Kişinin kendi hesabında yaptıkları
/// <see cref="AccountService"/>'te, öğretim elemanının öğrencilerine açtığı hesaplar <see cref="StudentListService"/>'tedir.
/// </summary>
public class UserService(ApplicationDbContext db, CourseAccessService access, UserManager<ApplicationUser> users, SessionService sessions, AuditService audit)
{
    /// <param name="students">Öğrenci hesapları kalabalık olacağı için ayrı listelenir.</param>
    /// <returns>İstenen hesaplar ve kurumdaki öğrenci hesabı sayısı.</returns>
    public async Task<(List<UserListItem> Users, int StudentCount)> ListAsync(ClaimsPrincipal admin, bool students)
    {
        var accounts = await access.Users(admin).Include(u => u.CourseAssignments).ThenInclude(a => a.Course).AsNoTracking()
            .Where(u => u.StudentId != null == students).OrderBy(u => u.FullName).ToListAsync();
        var list = new List<UserListItem>();
        foreach (var u in accounts)
            list.Add(new UserListItem { User = u, Roles = await users.GetRolesAsync(u), CourseCodes = u.CourseAssignments.Select(a => a.Course.Code).Distinct().Order().ToList() });
        return (list, students ? accounts.Count : await access.Users(admin).CountAsync(u => u.StudentId != null));
    }

    /// <returns>Hesap yöneticinin kurumunda değilse null.</returns>
    public async Task<UserDetails?> FindAsync(ClaimsPrincipal admin, string id)
    {
        var user = await access.Users(admin).Include(u => u.Student).FirstOrDefaultAsync(u => u.Id == id);
        return user is null ? null : new UserDetails(user, await users.GetRolesAsync(user),
            await db.CourseAssignments.Where(a => a.UserId == id).Select(a => a.CourseId).ToListAsync());
    }

    /// <summary>Formda, veritabanına bakmadan görülebilen hatalar; kayıt da aynı denetimi yapar.</summary>
    /// <param name="current">Düzenlenen hesap; yeni hesapta null.</param>
    public static List<FieldError> Validate(ClaimsPrincipal admin, UserInput input, UserDetails? current)
    {
        var errors = new List<FieldError>();

        if (string.IsNullOrEmpty(input.Role) || !AppRoles.Assignable.Contains(input.Role) && input.Role != current?.OldRole)
            errors.Add(new(nameof(input.Role), "Rol seçiniz."));
        if (input.Role != AppRoles.Ogrenci)
        {
            if (string.IsNullOrWhiteSpace(input.Email)) errors.Add(new(nameof(input.Email), "E-posta zorunludur."));
        }
        else if (StudentListParser.Digits(input.StudentNumber) is not { Length: > 0 } number)
            errors.Add(new(nameof(input.StudentNumber), "Öğrenci rolü için öğrenci numarası zorunludur."));
        else if (StudentListParser.Problem(number, ExamNaming.Clean(input.FullName), null) is { } problem)
            errors.Add(new(nameof(input.StudentNumber), problem + "."));
        if (current is not null && IsOwn(admin, current) && (!input.IsActive || input.Role != AppRoles.Yonetici))
            errors.Add(new("", "Kendi hesabınızı pasifleştiremez veya yönetici rolünüzü kaldıramazsınız."));
        return errors;
    }

    /// <summary>Yönetici kendi hesabını mı düzenliyor?</summary>
    public static bool IsOwn(ClaimsPrincipal admin, UserDetails details) => details.User.Id == admin.FindFirstValue(ClaimTypes.NameIdentifier);

    /// <summary>
    /// Hesabı geçici şifreyle açar. Hesap yöneticinin kurumuna girer; yeni yönetici hesabı ise kurumunu ilk girişinde kendisi seçer.
    /// </summary>
    /// <returns>Hesap açıldıysa geçici şifresi; yalnızca o an gösterilir.</returns>
    public async Task<(SaveResult Saved, FirstPassword? Password)> CreateAsync(ClaimsPrincipal admin, UserInput input)
    {
        var errors = Validate(admin, input, null);
        if (errors.Count > 0) return (SaveResult.Invalid(errors), null);
        var (student, taken) = await StudentOfAsync(admin, input, null);
        if (taken is not null) return (SaveResult.Invalid([taken]), null);

        var institutionId = await access.InstitutionIdAsync(admin);
        var newAdmin = input.Role == AppRoles.Yonetici;
        var user = new ApplicationUser
        {
            InstitutionId = newAdmin ? null : institutionId,
            HostInstitutionId = newAdmin ? institutionId : null,
            UserName = input.UserName.Trim(),
            Email = EmailOf(input),
            EmailConfirmed = true,
            FullName = input.FullName.Trim(),
            BirthYear = input.BirthYear,
            IsActive = input.IsActive,
            Student = student,
            HasFirstPassword = true
        };
        var password = TemporaryPassword.New(PasswordPolicy.OwnerOf(user));
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded) return (Refused(result), null);

        await users.AddToRoleAsync(user, input.Role);
        audit.Add("KullaniciOlusturuldu", nameof(ApplicationUser), user.Id, $"{user.UserName} ({AppRoles.DisplayName(input.Role)})");
        var courses = await AssignCoursesAsync(admin, user, input);
        await db.SaveChangesAsync();

        var message = student is not null ? OperationResult.Ok($"{user.FullName} oluşturuldu.")
            : newAdmin ? OperationResult.Ok($"{user.FullName} oluşturuldu. İlk girişinde kurumunu kendisi seçer; sizin kurumunuzu seçerse onayınız istenir.")
            : courses > 0 ? OperationResult.Ok($"{user.FullName} oluşturuldu ve {courses} derse atandı.")
            : OperationResult.Warn($"{user.FullName} oluşturuldu ama henüz dersi yok. Ders atamak için Düzenle'yi açıp derslerini işaretleyin.");
        return (message, new FirstPassword(user.UserName, user.FullName, null, password));
    }

    /// <summary>
    /// Şifresini unutan kullanıcıya geçici şifre verir; eski şifresi geçersiz olur, açık oturumları kapanır, kilidi kalkar.
    /// </summary>
    /// <returns>Yöneticinin kendi hesabıysa null: kendi şifresini Hesabım sayfasından değiştirir.</returns>
    public async Task<FirstPassword?> RenewPasswordAsync(ClaimsPrincipal admin, UserDetails details)
    {
        if (IsOwn(admin, details)) return null;
        var user = details.User;
        var password = TemporaryPassword.New(PasswordPolicy.OwnerOf(user));
        user.HasFirstPassword = true;
        var result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), password);
        if (!result.Succeeded) throw new InvalidOperationException("Geçici şifre verilemedi: " + string.Join(" ", result.Errors.Select(IdentityErrors.Translate)));
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        audit.Add("GeciciSifreVerildi", nameof(ApplicationUser), user.Id, user.UserName);
        await db.SaveChangesAsync();
        await sessions.EndAllAsync(user.Id, SessionEnd.SifreDegisti);
        return new FirstPassword(user.UserName!, user.FullName, null, password);
    }

    public async Task<SaveResult> UpdateAsync(ClaimsPrincipal admin, UserDetails current, UserInput input)
    {
        var errors = Validate(admin, input, current);
        if (errors.Count > 0) return SaveResult.Invalid(errors);
        var user = current.User;
        var (student, taken) = await StudentOfAsync(admin, input, user);
        if (taken is not null) return SaveResult.Invalid([taken]);

        user.FullName = input.FullName.Trim();
        user.Email = EmailOf(input);
        user.UserName = input.UserName.Trim();
        user.BirthYear = input.BirthYear;
        user.IsActive = input.IsActive;
        user.Student = student;
        if (input.Role != AppRoles.Yonetici)
        {
            // Kurumunu seçmemiş bir yöneticiye başka rol verilirse hesabı açan kuruma girer.
            user.InstitutionId ??= await access.InstitutionIdAsync(admin);
            user.RequestedInstitutionId = null;
        }

        var result = await users.UpdateAsync(user);
        if (!result.Succeeded) return Refused(result);

        var roleChanged = !current.Roles.SequenceEqual([input.Role]);
        if (roleChanged)
        {
            await users.RemoveFromRolesAsync(user, current.Roles);
            await users.AddToRoleAsync(user, input.Role);
        }
        await AssignCoursesAsync(admin, user, input);

        // Güvenlik damgası yenilenir: açık oturumlardaki eski bilgiler kullanılamaz.
        await users.UpdateSecurityStampAsync(user);

        var role = (roleChanged ? string.Join(", ", current.Roles.Select(AppRoles.DisplayName)) + " → " : "") + AppRoles.DisplayName(input.Role);
        audit.Add("KullaniciGuncellendi", nameof(ApplicationUser), user.Id, $"{user.UserName}, rol: {role}, {(user.IsActive ? "aktif" : "pasif")}");
        await db.SaveChangesAsync();
        if (roleChanged || !user.IsActive) await sessions.EndAllAsync(user.Id, SessionEnd.HesapDegisti); // hemen yansır
        return OperationResult.Ok("Kullanıcı güncellendi.");
    }

    /// <summary>
    /// Formda işaretli dersleri atar, işareti kaldırılanları çıkarır (kaydı çağıran yapar). Yönetici ve öğrenci derse
    /// atanmaz; hesap bu rollere geçerse eski atamaları kalkar.
    /// </summary>
    /// <returns>Kullanıcının ders sayısı.</returns>
    private async Task<int> AssignCoursesAsync(ClaimsPrincipal admin, ApplicationUser user, UserInput input)
    {
        List<int> wanted = AppRoles.OnCourses.Contains(input.Role) ? [.. input.CourseIds] : [];
        var current = await db.CourseAssignments.Include(a => a.Course).Where(a => a.UserId == user.Id).ToListAsync();
        var added = await access.Courses(admin).Where(c => wanted.Contains(c.Id) && !c.Assignments.Any(a => a.UserId == user.Id)).ToListAsync();
        var removed = current.Where(a => !wanted.Contains(a.CourseId)).ToList();
        foreach (var course in added)
        {
            db.CourseAssignments.Add(new CourseAssignment { CourseId = course.Id, UserId = user.Id });
            audit.Add("DerseKullaniciAtandi", nameof(Course), course.Id, $"{user.UserName} → {course.Code}");
        }
        foreach (var assignment in removed)
        {
            db.CourseAssignments.Remove(assignment);
            audit.Add("DerstenKullaniciCikarildi", nameof(Course), assignment.CourseId, $"{user.UserName}, {assignment.Course.Code}");
        }
        return current.Count - removed.Count + added.Count;
    }

    /// <summary>
    /// Öğrenci rolünde hesabın bağlanacağı öğrenci kaydı (yoksa oluşturulur, adı formdaki adla aynı yapılır); diğer rollerde null.
    /// </summary>
    private async Task<(Student? Student, FieldError? Error)> StudentOfAsync(ClaimsPrincipal admin, UserInput input, ApplicationUser? user)
    {
        if (input.Role != AppRoles.Ogrenci) return (null, null);
        var number = StudentListParser.Digits(input.StudentNumber);
        var institutionId = await access.InstitutionIdAsync(admin);
        var student = await db.Students.Include(s => s.Account).FirstOrDefaultAsync(s => s.InstitutionId == institutionId && s.StudentNumber == number);
        if (student?.Account is { } account && account.Id != user?.Id)
            return (null, new(nameof(input.StudentNumber), $"Bu öğrencinin zaten bir hesabı var ({account.UserName})."));
        student ??= new Student { StudentNumber = number, InstitutionId = institutionId };
        student.FullName = ExamNaming.Clean(input.FullName);
        return (student, null);
    }

    private static SaveResult Refused(IdentityResult result) => SaveResult.Invalid([.. result.Errors.Select(e => new FieldError("", IdentityErrors.Translate(e)))]);

    private static string? EmailOf(UserInput input) => string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim();
}

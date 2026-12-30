using System.Linq.Expressions;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Ders formunda girilenler. Dersin kurumu formda yoktur; yöneticinin kurumudur.</summary>
/// <param name="TeacherId">Yalnızca yeni derste: ders açılırken atanan öğretim elemanı.</param>
public sealed record CourseInput(string Code, string Name, string Term, string? Department, string? Description, string? TeacherId = null);

/// <summary>Ders formundaki seçenekler.</summary>
public sealed record CourseFormOptions(string? Institution, List<ChoiceGroup> Departments, List<AssignableUser> Teachers);

/// <summary>Derse atanabilecek kullanıcı.</summary>
public sealed record AssignableUser(string Id, string FullName, string Role);

/// <summary>Dersin konusu ve kaç sınavda, kaç soruya bağlandığı.</summary>
public sealed record TopicListItem(int Id, string Name, int QuestionCount, int ExamCount);

/// <summary>Ders sayfasında gösterilenler.</summary>
public class CourseOverview
{
    public Course Course { get; set; } = null!;

    /// <summary>Kullanıcının görebildiği sınavlar; yöneticide boştur, ona yalnızca <see cref="ExamCount"/> gösterilir.</summary>
    public List<Exam> Exams { get; set; } = [];
    public int ExamCount { get; set; }
    public List<TopicListItem> Topics { get; set; } = [];
    public List<(CourseAssignment Assignment, IList<string> Roles)> Assignments { get; set; } = [];
    public List<AssignableUser> AssignableUsers { get; set; } = [];
    public int StudentCount { get; set; }
}

/// <summary>
/// Dersler ve ders ↔ kullanıcı atamaları. Ekleme, düzenleme, silme ve atama yöneticinindir ve yalnızca kendi kurumunda çalışır;
/// kullanıcının göremeyeceği ders hiç yokmuş gibi null döner.
/// </summary>
public class CourseService(ApplicationDbContext db, CourseAccessService access, DepartmentService departments, UserManager<ApplicationUser> users, AuditService audit)
{
    // ------------------------------------------------------------------ Bulma

    /// <summary>Kullanıcının dersleri, yeni dönemden eskiye.</summary>
    public Task<List<CourseListItem>> ListAsync(ClaimsPrincipal user) => access.ListAsync(access.Courses(user), user);

    /// <summary>Ders ve bölümü; yalnızca göstermek için.</summary>
    public Task<Course?> FindAsync(ClaimsPrincipal user, int id) =>
        access.Courses(user).Include(c => c.Department).AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);

    public Task<bool> ExistsAsync(ClaimsPrincipal user, int id) => access.Courses(user).AnyAsync(c => c.Id == id);

    public async Task<CourseOverview?> OverviewAsync(ClaimsPrincipal user, int id)
    {
        if (await FindAsync(user, id) is not { } course) return null;

        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var counts = (await access.ListAsync(access.Courses(user).Where(c => c.Id == id), user))[0];
        var overview = new CourseOverview
        {
            Course = course,
            Topics = await access.CourseTopics(user).Where(t => t.CourseId == id).OrderBy(t => t.SortOrder)
                .Select(t => new TopicListItem(t.Id, t.Name, t.Questions.Count(q => q.Exam.CreatedById == userId),
                    t.Questions.Where(q => q.Exam.CreatedById == userId).Select(q => q.ExamId).Distinct().Count()))
                .ToListAsync(),
            Exams = await access.Exams(user).Where(e => e.CourseId == id).OrderByDescending(e => e.ExamDate).ToListAsync(),
            ExamCount = counts.ExamCount,
            StudentCount = counts.StudentCount
        };

        foreach (var a in await db.CourseAssignments.Include(a => a.User).Where(a => a.CourseId == id).OrderBy(a => a.User.FullName).ToListAsync())
            overview.Assignments.Add((a, await users.GetRolesAsync(a.User)));

        if (user.IsInRole(AppRoles.Yonetici))
            foreach (var role in AppRoles.OnCourses)
                overview.AssignableUsers.AddRange(await AssignableAsync(user, role, u => !u.CourseAssignments.Any(a => a.CourseId == id)));
        return overview;
    }

    public async Task<CourseFormOptions> OptionsAsync(ClaimsPrincipal admin)
    {
        var institution = await access.InstitutionAsync(admin);
        return new CourseFormOptions(institution?.Name, await departments.OptionsAsync(institution?.Id),
            await AssignableAsync(admin, AppRoles.OgretimElemani, _ => true));
    }

    private Task<List<AssignableUser>> AssignableAsync(ClaimsPrincipal admin, string role, Expression<Func<ApplicationUser, bool>> filter) =>
        access.StaffOf(admin, role).Where(filter).OrderBy(u => u.FullName).Select(u => new AssignableUser(u.Id, u.FullName, role)).ToListAsync();

    // ------------------------------------------------------------------ Ekleme, düzenleme, silme

    public async Task<SaveResult> CreateAsync(ClaimsPrincipal admin, CourseInput form)
    {
        var teacher = string.IsNullOrEmpty(form.TeacherId) ? null
            : await access.StaffOf(admin, AppRoles.OgretimElemani).FirstOrDefaultAsync(u => u.Id == form.TeacherId);
        if (teacher is null && !string.IsNullOrEmpty(form.TeacherId))
            return SaveResult.Invalid([new(nameof(form.TeacherId), "Listeden bir öğretim elemanı seçin.")]);
        var input = Clean(form);
        var (error, department) = await CheckAsync(admin, input, id: null);
        if (error is not null) return SaveResult.Invalid([error]);

        var course = new Course
        {
            Code = input.Code, Name = input.Name, Term = input.Term, Description = input.Description,
            InstitutionId = await access.InstitutionIdAsync(admin), Department = department, CreatedById = admin.FindFirstValue(ClaimTypes.NameIdentifier)
        };
        if (teacher is not null) course.Assignments.Add(new CourseAssignment { UserId = teacher.Id });
        db.Courses.Add(course);
        await db.SaveChangesAsync();
        audit.Add("DersOlusturuldu", nameof(Course), course.Id, $"{course.Code} - {course.Name} ({course.Term})");
        if (teacher is not null) audit.Add("DerseKullaniciAtandi", nameof(Course), course.Id, $"{teacher.UserName} → {course.Code}");
        await db.SaveChangesAsync();

        return teacher is not null
            ? OperationResult.Ok($"{course.Name} dersi eklendi ve {teacher.FullName} adlı öğretim elemanına atandı.", course.Id)
            : OperationResult.Warn($"{course.Name} dersi eklendi. Sınav hazırlanabilmesi için aşağıdan bir öğretim elemanı atayın.", course.Id);
    }

    /// <returns>Ders yöneticinin kurumunda değilse null.</returns>
    public async Task<SaveResult?> UpdateAsync(ClaimsPrincipal admin, int id, CourseInput form)
    {
        var course = await access.Courses(admin).Include(c => c.Department).FirstOrDefaultAsync(c => c.Id == id);
        if (course is null) return null;
        var input = Clean(form);
        var (error, department) = await CheckAsync(admin, input, id);
        if (error is not null) return SaveResult.Invalid([error]);

        course.Department = department;
        (course.Code, course.Name, course.Term, course.Description) = (input.Code, input.Name, input.Term, input.Description);
        audit.Add("DersGuncellendi", nameof(Course), course.Id, $"{course.Code} - {course.Name}");
        await db.SaveChangesAsync();
        return OperationResult.Ok("Ders güncellendi.", id);
    }

    /// <returns>Ders yöneticinin kurumunda değilse null.</returns>
    public async Task<OperationResult?> DeleteAsync(ClaimsPrincipal admin, int id)
    {
        var course = await access.Courses(admin).FirstOrDefaultAsync(c => c.Id == id);
        if (course is null) return null;
        if (await db.Exams.AnyAsync(e => e.CourseId == id)) return OperationResult.Fail("Sınavı bulunan ders silinemez.");

        db.Courses.Remove(course);
        audit.Add("DersSilindi", nameof(Course), id, $"{course.Code} - {course.Name}");
        await db.SaveChangesAsync();
        return OperationResult.Ok("Ders silindi.");
    }

    private static CourseInput Clean(CourseInput input) => input with
    {
        Code = input.Code.Trim().ToUpperInvariant(),
        Name = input.Name.Trim(),
        Term = input.Term.Trim(),
        Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim()
    };

    /// <summary>Kurumun bölümünü bulur (yoksa bağlama ekler) ve aynı bölüm + dönemde kod tekrarını denetler.</summary>
    private async Task<(FieldError? Error, Department? Department)> CheckAsync(ClaimsPrincipal admin, CourseInput input, int? id)
    {
        var institution = await access.InstitutionAsync(admin);
        var department = institution is null || string.IsNullOrWhiteSpace(input.Department) ? null : await departments.FindOrCreateAsync(institution.Name, input.Department);
        int? departmentId = department is { Id: > 0 } ? department.Id : null;
        // Yeni oluşturulan bölümde çakışma olamaz; bölümsüz dersler kendi aralarında denetlenir.
        if ((department is null || departmentId is not null)
            && await access.Courses(admin).AnyAsync(c => c.Id != id && c.Code == input.Code && c.Term == input.Term && c.DepartmentId == departmentId))
            return (new(nameof(input.Code), department is null
                ? "Bu dönemde aynı kodlu bir ders zaten var."
                : "Bu bölümde, bu dönemde aynı kodlu bir ders zaten var."), null);
        return (null, department);
    }

    // ------------------------------------------------------------------ Ders ↔ kullanıcı atamaları

    /// <returns>Ders yöneticinin kurumunda değilse veya kullanıcı derse atanamıyorsa (yönetici, öğrenci) null.</returns>
    public async Task<OperationResult?> AssignAsync(ClaimsPrincipal admin, int id, string userId)
    {
        var course = await access.Courses(admin).FirstOrDefaultAsync(c => c.Id == id);
        var user = await access.StaffOf(admin, AppRoles.OnCourses).FirstOrDefaultAsync(u => u.Id == userId);
        if (course is null || user is null) return null;

        if (!await db.CourseAssignments.AnyAsync(a => a.CourseId == id && a.UserId == userId))
        {
            db.CourseAssignments.Add(new CourseAssignment { CourseId = id, UserId = userId });
            audit.Add("DerseKullaniciAtandi", nameof(Course), id, $"{user.UserName} → {course.Code}");
            await db.SaveChangesAsync();
        }
        return OperationResult.Ok($"{user.FullName} derse atandı.");
    }

    /// <returns>Atama yöneticinin kurumundaki bu derste değilse null.</returns>
    public async Task<OperationResult?> UnassignAsync(ClaimsPrincipal admin, int id, int assignmentId)
    {
        var courses = access.Courses(admin);
        var assignment = await db.CourseAssignments.Include(a => a.User)
            .FirstOrDefaultAsync(a => a.Id == assignmentId && a.CourseId == id && courses.Any(c => c.Id == id));
        if (assignment is null) return null;

        db.CourseAssignments.Remove(assignment);
        audit.Add("DerstenKullaniciCikarildi", nameof(Course), id, assignment.User.UserName);
        await db.SaveChangesAsync();
        var exams = await db.Exams.CountAsync(e => e.CourseId == id && e.CreatedById == assignment.UserId);
        return exams == 0
            ? OperationResult.Ok($"{assignment.User.FullName} dersten çıkarıldı.")
            : OperationResult.Warn($"{assignment.User.FullName} dersten çıkarıldı. Bu derste hazırladığı {exams} sınavı artık hiçbir öğretim elemanı açamaz; paneldeki Sınav Devri'nden başka bir öğretim elemanına devredebilirsiniz.");
    }
}

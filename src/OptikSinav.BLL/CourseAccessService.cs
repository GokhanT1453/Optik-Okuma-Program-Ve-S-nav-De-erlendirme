using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Listelerde ve seçimlerde gösterilen ders bilgisi. Öğretim elemanına kendi öğrenci ve sınav sayısı gösterilir.</summary>
/// <param name="Teachers">Derse atanmış etkin öğretim elemanlarının adları.</param>
public sealed record CourseListItem(int Id, string Code, string Name, string Term, string? University, string? Department,
    int StudentCount, int ExamCount, List<string> Teachers)
{
    /// <summary>"Ege Üniversitesi, Matematik"; dersin bölümü girilmemişse null.</summary>
    public string? DepartmentText => University is null ? null : $"{University}, {Department}";
}

/// <summary>
/// Kim neyi görür. Bütün ders, sınav, kullanıcı ve kayıt sorguları bu servisten geçer; böylece başkasının sınavına veya başka
/// kurumun kullanıcısına adresi yazılarak da erişilemez.
/// <list type="bullet">
/// <item>Yönetici: yalnızca kendi kurumunun kullanıcıları, dersleri ve işlem kayıtları. Hiçbir sınavı görmez.</item>
/// <item>Öğretim elemanı: yalnızca atandığı dersler; oradaki sınav, öğrenci listesi ve konulardan yalnızca kendisininkiler.</item>
/// <item>Kontrol görevlisi ve eski rapor izleyici: atandığı derslerin sınavları (işleri başkasının sınavında yardım etmektir).</item>
/// <item>Öğrenci: hiçbir dersin verisi (derse atanmış olsa bile); kendi sonuçları StudentResultService'ten gelir.</item>
/// </list>
/// Sorgular (IQueryable) yalnızca iş katmanının içinde kullanılır; ekranlar servislerin hazırladığı sonucu alır.
/// Kurum bilgisi oturumda taşınmaz, her sorguda hesaptan okunur: kurumunu yeni seçen veya eski oturumu açık olan kullanıcı da
/// doğru sınırla çalışır.
/// </summary>
public class CourseAccessService(ApplicationDbContext db)
{
    private static string? IdOf(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier);

    /// <summary>Kullanıcının kurumu; yönetici henüz seçmediyse null.</summary>
    public Task<Institution?> InstitutionAsync(ClaimsPrincipal user)
    {
        var userId = IdOf(user);
        return db.Users.Where(u => u.Id == userId).Select(u => u.Institution).FirstOrDefaultAsync();
    }

    public async Task<int?> InstitutionIdAsync(ClaimsPrincipal user) => (await InstitutionAsync(user))?.Id;

    // ------------------------------------------------------------------ Dersler ve sınavlar

    internal IQueryable<Course> Courses(ClaimsPrincipal user)
    {
        var userId = IdOf(user);
        if (user.IsInRole(AppRoles.Yonetici))
            return db.Courses.Where(c => c.InstitutionId != null && db.Users.Any(u => u.Id == userId && u.InstitutionId == c.InstitutionId));
        if (user.IsInRole(AppRoles.Ogrenci)) return db.Courses.Where(_ => false);
        return db.Courses.Where(c => c.Assignments.Any(a => a.UserId == userId));
    }

    internal IQueryable<Exam> Exams(ClaimsPrincipal user)
    {
        if (user.IsInRole(AppRoles.Yonetici) || user.IsInRole(AppRoles.Ogrenci)) return db.Exams.Where(_ => false);

        var userId = IdOf(user);
        var exams = db.Exams.Where(e => e.Course.Assignments.Any(a => a.UserId == userId));
        return user.IsInRole(AppRoles.OgretimElemani) ? exams.Where(e => e.CreatedById == userId) : exams;
    }

    /// <summary>
    /// Rapor izleyici (0.13 öncesinin rolü) yalnızca kesinleşmiş sınavların raporlarını görür; diğerleri ön izleme de görebilir.
    /// </summary>
    internal IQueryable<Exam> ReportableExams(ClaimsPrincipal user)
    {
        var exams = Exams(user);
        return IsReportViewerOnly(user)
            ? exams.Where(e => e.Status == ExamStatus.Kesinlesti)
            : exams.Where(e => e.Status >= ExamStatus.OkumaDevamEdiyor);
    }

    public static bool IsReportViewerOnly(ClaimsPrincipal user) =>
        user.IsInRole(AppRoles.RaporIzleyici)
        && !user.IsInRole(AppRoles.OgretimElemani)
        && !user.IsInRole(AppRoles.KontrolGorevlisi);

    /// <summary>Dersleri yeni dönemden eskiye, koda göre sıralı listeler.</summary>
    internal Task<List<CourseListItem>> ListAsync(IQueryable<Course> courses, ClaimsPrincipal user)
    {
        var teachers = ActiveUsersIn(AppRoles.OgretimElemani);
        var owner = user.IsInRole(AppRoles.OgretimElemani) ? IdOf(user) : null;
        return courses.AsNoTracking().OrderByDescending(c => c.Term).ThenBy(c => c.Code)
            .Select(c => new CourseListItem(c.Id, c.Code, c.Name, c.Term,
                c.Department == null ? null : c.Department.University, c.Department == null ? null : c.Department.Name,
                c.Students.Where(s => owner == null || s.OwnerId == null || s.OwnerId == owner).Select(s => s.StudentId).Distinct().Count(),
                c.Exams.Count(e => owner == null || e.CreatedById == owner),
                c.Assignments.Where(a => teachers.Any(t => t.Id == a.UserId)).OrderBy(a => a.User.FullName).Select(a => a.User.FullName).ToList()))
            .ToListAsync();
    }

    // ------------------------------------------------------------------ Öğretim elemanının öğrenci listesi, konuları ve şablonları

    /// <summary>Kullanıcının kendi derslerindeki kendi öğrenci listesi satırları (ve sahibi belli olmayan eski satırlar).</summary>
    internal IQueryable<CourseStudent> CourseStudents(ClaimsPrincipal user)
    {
        var userId = IdOf(user);
        var courses = Courses(user);
        return db.CourseStudents.Where(s => (s.OwnerId == null || s.OwnerId == userId) && courses.Any(c => c.Id == s.CourseId));
    }

    /// <summary>Kullanıcının kendi derslerindeki kendi konuları (ve sahibi belli olmayan eski konular).</summary>
    internal IQueryable<CourseTopic> CourseTopics(ClaimsPrincipal user)
    {
        var userId = IdOf(user);
        var courses = Courses(user);
        return db.CourseTopics.Where(t => (t.OwnerId == null || t.OwnerId == userId) && courses.Any(c => c.Id == t.CourseId));
    }

    /// <summary>
    /// Kullanıcının seçebildiği optik şablonları: kendi tanıttıkları, kendi sınavlarında kullanılanlar ve kurumun ortak
    /// şablonları. Ortak şablon, tanıtan hesap artık öğretim elemanı olmadığı için sahipsiz kalandır. Şablonu yalnızca sahibi
    /// değiştirebilir (<see cref="OwnTemplates"/>); diğerleri kullanır veya kopyasını alır.
    /// </summary>
    internal IQueryable<FormTemplate> Templates(ClaimsPrincipal user)
    {
        var userId = IdOf(user);
        var teachers = ActiveUsersIn(AppRoles.OgretimElemani);
        return db.FormTemplates.Where(t => t.CreatedById == userId || t.Exams.Any(e => e.CreatedById == userId)
            || (t.IsActive && db.Users.Any(u => u.Id == userId && u.InstitutionId == t.InstitutionId) && !teachers.Any(o => o.Id == t.CreatedById)));
    }

    internal IQueryable<FormTemplate> OwnTemplates(ClaimsPrincipal user)
    {
        var userId = IdOf(user);
        return db.FormTemplates.Where(t => t.CreatedById == userId);
    }

    // ------------------------------------------------------------------ Yöneticinin kurumu

    /// <summary>Yöneticinin kurumundaki hesaplar ve oradan açılmış, kurumunu henüz seçmemiş yönetici hesapları.</summary>
    internal IQueryable<ApplicationUser> Users(ClaimsPrincipal admin)
    {
        var userId = IdOf(admin);
        return db.Users.Where(u => db.Users.Any(me => me.Id == userId && me.InstitutionId != null
            && (u.InstitutionId == me.InstitutionId || (u.InstitutionId == null && u.HostInstitutionId == me.InstitutionId))));
    }

    /// <summary>Yöneticinin kurumunda, verilen rollerden birindeki etkin kullanıcılar.</summary>
    internal IQueryable<ApplicationUser> StaffOf(ClaimsPrincipal admin, params string[] roles)
    {
        var active = ActiveUsersIn(roles);
        return Users(admin).Where(u => active.Any(a => a.Id == u.Id));
    }

    /// <summary>Etkin bir öğretim elemanı atanmamış dersler: bu derslerde kimse sınav hazırlayamaz.</summary>
    internal IQueryable<Course> CoursesWithoutTeacher(ClaimsPrincipal admin)
    {
        var teachers = ActiveUsersIn(AppRoles.OgretimElemani);
        return Courses(admin).Where(c => !c.Assignments.Any(a => teachers.Any(t => t.Id == a.UserId)));
    }

    internal IQueryable<AuditLog> AuditLogs(ClaimsPrincipal admin)
    {
        var userId = IdOf(admin);
        return db.AuditLogs.Where(l => l.InstitutionId != null && db.Users.Any(u => u.Id == userId && u.InstitutionId == l.InstitutionId));
    }

    /// <summary>Verilen rollerden birindeki etkin kullanıcılar. Kurum sınırı yoktur; sonucu kullanıcıya doğrudan gösterilmez.</summary>
    internal IQueryable<ApplicationUser> ActiveUsersIn(params string[] roles) =>
        db.Users.Where(u => u.IsActive && db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && roles.Contains(r.Name))));
}

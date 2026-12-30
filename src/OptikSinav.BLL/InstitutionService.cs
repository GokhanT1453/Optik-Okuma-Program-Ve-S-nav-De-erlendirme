using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Yöneticinin kurumu: adı, yöneticileri ve katılma istekleri.</summary>
public class InstitutionOverview
{
    public Institution Institution { get; set; } = null!;
    public List<ApplicationUser> Admins { get; set; } = [];
    public List<ApplicationUser> Requests { get; set; } = [];
    public int CourseCount { get; set; }

    /// <summary>Kurum henüz boş: yanlış seçildiyse başka kurum seçilebilir.</summary>
    public bool CanLeave { get; set; }
}

/// <summary>
/// Yöneticinin kurumunu seçmesi. Yöneticisi olmayan kuruma doğrudan geçilir; kendi yöneticisi olan kuruma ancak o yönetici
/// onaylarsa. Aksi halde başka bir kurumun yöneticisi, adını seçerek oranın kullanıcılarını görebilirdi.
/// </summary>
public class InstitutionService(ApplicationDbContext db, CourseAccessService access, AuditService audit)
{
    /// <summary>
    /// Sistemde kayıtlı kurumların adları; seçim ekranında önce bunlar önerilir ki ikinci yönetici aynı kurumu başka bir adla
    /// yeniden açmasın. Yöneticilerinin kim olduğu gösterilmez.
    /// </summary>
    public Task<List<string>> NamesAsync() => db.Institutions.OrderBy(i => i.Name).Select(i => i.Name).ToListAsync();

    /// <summary>Yöneticisinin onayı beklenen kurumun adı; istek yoksa null.</summary>
    public Task<string?> RequestedNameAsync(ApplicationUser admin) =>
        db.Institutions.Where(i => i.Id == admin.RequestedInstitutionId).Select(i => i.Name).FirstOrDefaultAsync();

    /// <summary>Kurumu seçer; listede yoksa oluşturur. Kurumun yöneticisi varsa katılma isteği bırakır.</summary>
    public async Task<OperationResult> ChooseAsync(ApplicationUser admin, string? name)
    {
        var clean = ExamNaming.Clean(name);
        if (Problem(clean) is { } problem) return OperationResult.Fail(problem);

        await using var transaction = await db.Database.BeginTransactionAsync();
        var all = await db.Institutions.ToListAsync();
        var institution = all.FirstOrDefault(i => ExamNaming.SameName(i.Name, clean));
        if (institution is not null && await access.ActiveUsersIn(AppRoles.Yonetici).AnyAsync(u => u.InstitutionId == institution.Id))
        {
            admin.RequestedInstitutionId = institution.Id;
            audit.Add("KurumaKatilmaIstendi", nameof(ApplicationUser), admin.Id, $"{admin.UserName} → {institution.Name}", institution.Id);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return OperationResult.Warn($"{institution.Name} kurumunun yöneticisi var. Katılma isteğiniz ona gönderildi.");
        }

        if (institution is null)
        {
            db.Institutions.Add(institution = new Institution { Name = clean });
            await db.SaveChangesAsync();
            if (all.Count == 0) await InstitutionBackfill.AdoptAsync(db, [institution]); // kurumdan önceki kayıtlar ilk kuruma geçer
        }
        Join(admin, institution.Id);
        audit.Add("KurumSecildi", nameof(Institution), institution.Id, $"{admin.UserName}: {institution.Name}", institution.Id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return OperationResult.Ok($"Kurumunuz: {institution.Name}. Bundan sonra yalnızca bu kurumun kullanıcılarını ve derslerini görürsünüz.");
    }

    public async Task CancelRequestAsync(ApplicationUser admin)
    {
        if (admin.RequestedInstitutionId is not { } requested) return;
        admin.RequestedInstitutionId = null;
        audit.Add("KurumaKatilmaIstegiGeriAlindi", nameof(ApplicationUser), admin.Id, admin.UserName, requested);
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Kurumun yöneticisi

    /// <param name="admin"><paramref name="principal"/>'ın hesabı.</param>
    public async Task<InstitutionOverview> OverviewAsync(ClaimsPrincipal principal, ApplicationUser admin, int institutionId) => new()
    {
        Institution = await db.Institutions.AsNoTracking().SingleAsync(i => i.Id == institutionId),
        Admins = await access.StaffOf(principal, AppRoles.Yonetici).Where(u => u.InstitutionId == institutionId).OrderBy(u => u.FullName).AsNoTracking().ToListAsync(),
        Requests = await RequestsAsync(institutionId),
        CourseCount = await access.Courses(principal).CountAsync(),
        CanLeave = await IsEmptyAsync(institutionId, admin.Id)
    };

    /// <summary>Kuruma katılmak isteyen etkin yönetici hesapları.</summary>
    public Task<List<ApplicationUser>> RequestsAsync(int institutionId) =>
        access.ActiveUsersIn(AppRoles.Yonetici).Where(u => u.InstitutionId == null && u.RequestedInstitutionId == institutionId)
            .OrderBy(u => u.FullName).AsNoTracking().ToListAsync();

    /// <returns>Bu kuruma bekleyen bir isteği yoksa null.</returns>
    public async Task<OperationResult?> DecideAsync(int institutionId, string userId, bool approve)
    {
        var user = await access.ActiveUsersIn(AppRoles.Yonetici)
            .FirstOrDefaultAsync(u => u.Id == userId && u.InstitutionId == null && u.RequestedInstitutionId == institutionId);
        if (user is null) return null;

        if (approve) Join(user, institutionId);
        else user.RequestedInstitutionId = null;
        audit.Add(approve ? "KurumaKatilmaOnaylandi" : "KurumaKatilmaReddedildi", nameof(ApplicationUser), user.Id, user.UserName, institutionId);
        await db.SaveChangesAsync();
        return OperationResult.Ok(approve ? $"{user.FullName} artık kurumunuzun yöneticilerinden biri." : $"{user.FullName} adlı yöneticinin isteği reddedildi.");
    }

    /// <summary>Yanlış yazılmış adı düzeltir. Yeni sınav adları yeni adla başlar; önceki sınavların adı değişmez.</summary>
    public async Task<OperationResult> RenameAsync(int institutionId, string? name)
    {
        var clean = ExamNaming.Clean(name);
        if (Problem(clean) is { } problem) return OperationResult.Fail(problem);

        var all = await db.Institutions.ToListAsync();
        var institution = all.Single(i => i.Id == institutionId);
        if (institution.Name == clean) return OperationResult.Ok("Değiştirilen bir bilgi yok.");
        if (all.Any(i => i.Id != institutionId && ExamNaming.SameName(i.Name, clean)))
            return OperationResult.Fail("Bu adla başka bir kurum kayıtlı. O kuruma geçmek için sizi oranın yöneticisi kabul etmelidir.");

        // Bölümlerin üniversite adı kurumun adıdır; aynı bölüm yeni adla zaten kayıtlıysa (dersi kalmamış eski kayıt) ona geçilir.
        var departments = await db.Departments.Include(d => d.Courses).ToListAsync();
        foreach (var department in departments.Where(d => ExamNaming.SameName(d.University, institution.Name)))
        {
            var twin = departments.FirstOrDefault(d => d != department && ExamNaming.SameName(d.University, clean) && ExamNaming.SameName(d.Name, department.Name));
            if (twin is null) { department.University = clean; continue; }
            foreach (var course in department.Courses.ToList()) course.Department = twin;
        }
        audit.Add("KurumAdiDegisti", nameof(Institution), institutionId, $"{institution.Name} → {clean}", institutionId);
        institution.Name = clean;
        await db.SaveChangesAsync();
        return OperationResult.Ok($"Kurumunuzun adı {clean} oldu. Önceden hazırlanmış sınavların adı değişmez.");
    }

    /// <summary>Kurumda yöneticinin kendisinden başka hiçbir kayıt yok mu? Yanlış kurum seçen yönetici yalnızca o zaman geri dönebilir.</summary>
    public async Task<bool> IsEmptyAsync(int institutionId, string adminId) =>
        !await db.Courses.AnyAsync(c => c.InstitutionId == institutionId)
        && !await db.Students.AnyAsync(s => s.InstitutionId == institutionId)
        && !await db.FormTemplates.AnyAsync(t => t.InstitutionId == institutionId)
        && !await db.Users.AnyAsync(u => u.Id != adminId
            && (u.InstitutionId == institutionId || u.RequestedInstitutionId == institutionId || (u.InstitutionId == null && u.HostInstitutionId == institutionId)));

    public async Task<OperationResult> LeaveAsync(ApplicationUser admin)
    {
        if (admin.InstitutionId is not { } id || !await IsEmptyAsync(id, admin.Id))
            return OperationResult.Fail("Kurumda ders veya kullanıcı olduğu için kurum değiştirilemez.");
        admin.InstitutionId = null;
        if (admin.HostInstitutionId == id) admin.HostInstitutionId = null;
        await db.SaveChangesAsync();
        await db.AuditLogs.Where(l => l.InstitutionId == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.InstitutionId, (int?)null));
        await db.Institutions.Where(i => i.Id == id).ExecuteDeleteAsync();
        return OperationResult.Ok("Şimdi doğru kurumu seçin.");
    }

    private static void Join(ApplicationUser admin, int institutionId)
    {
        admin.InstitutionId = institutionId;
        admin.RequestedInstitutionId = null;
    }

    private static string? Problem(string name) =>
        name.Length == 0 ? "Kurumunuzu listeden seçin veya adını yazın."
        : name.Length is < 3 or > Institution.MaxNameLength ? $"Kurum adı 3-{Institution.MaxNameLength} karakter olmalı."
        : null;
}

/// <summary>
/// 0.16 öncesinde kurum yoktu: bütün yöneticiler her şeyi görüyordu. Güncellemeden sonraki ilk açılışta kurumlar, derslerin
/// üniversite adlarından oluşturulur ve eski kayıtlar yerlerine dağıtılır. Yöneticilere kurum verilmez; ilk girişte seçerler.
/// </summary>
public static class InstitutionBackfill
{
    /// <summary>Açılışta çağrılır; yalnızca bir kez iş yapar. Hiçbir dersin bölümü yazılı değilse kurumu ilk yönetici belirler.</summary>
    public static async Task RunAsync(ApplicationDbContext db, ILogger logger)
    {
        if (await db.Institutions.AnyAsync()) return;
        var names = await db.Departments.Where(d => d.Courses.Any()).OrderBy(d => d.Id).Select(d => d.University).ToListAsync();
        var institutions = new List<Institution>();
        foreach (var name in names.Select(ExamNaming.Clean))
            if (name.Length > 0 && !institutions.Any(i => ExamNaming.SameName(i.Name, name))) institutions.Add(new Institution { Name = name });
        if (institutions.Count == 0) return;

        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Institutions.AddRange(institutions);
        await db.SaveChangesAsync();
        await AdoptAsync(db, institutions);
        await transaction.CommitAsync();
        logger.LogInformation("Kayıtlar kurumlara yerleştirildi: {Institutions}", string.Join(", ", institutions.Select(i => i.Name)));
    }

    /// <summary>Kurumu olmayan kayıtları verilen kurumlara dağıtır; nereye ait olduğu anlaşılmayan, dersi en çok olan kuruma geçer.</summary>
    public static async Task AdoptAsync(ApplicationDbContext db, IReadOnlyList<Institution> institutions)
    {
        var courses = await db.Courses.Include(c => c.Department).Include(c => c.Assignments).Where(c => c.InstitutionId == null).ToListAsync();
        int? Of(Course c) => c.Department is not { } d ? null : institutions.FirstOrDefault(i => ExamNaming.SameName(i.Name, d.University))?.Id;
        var main = institutions.OrderByDescending(i => courses.Count(c => Of(c) == i.Id)).First().Id;
        foreach (var course in courses) course.InstitutionId = Of(course) ?? main;
        var placeOf = courses.ToDictionary(c => c.Id, c => c.InstitutionId!.Value);
        int Common(IEnumerable<int> courseIds, int fallback) => courseIds.Where(placeOf.ContainsKey).GroupBy(c => placeOf[c])
            .OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefault() ?? fallback;

        // Öğrenci: kâğıtlarının ve listelerinin bulunduğu kurum
        var studentCourses = (await db.StudentExamPapers.Where(p => p.StudentId != null).Select(p => new { Id = p.StudentId!.Value, p.Exam.CourseId }).ToListAsync())
            .Concat(await db.CourseStudents.Select(s => new { Id = s.StudentId, s.CourseId }).ToListAsync()).ToLookup(x => x.Id, x => x.CourseId);
        var students = await db.Students.Where(s => s.InstitutionId == null).ToListAsync();
        foreach (var student in students) student.InstitutionId = Common(studentCourses[student.Id], main);

        // Kullanıcı: atandığı derslerin kurumu. Yönetici kurumunu kendisi seçer, o zamana kadar hesabını bu kurum görür.
        async Task<HashSet<string>> InRoleAsync(string role) =>
            await db.UserRoles.Where(ur => db.Roles.Any(r => r.Id == ur.RoleId && r.Name == role)).Select(ur => ur.UserId).ToHashSetAsync();
        var admins = await InRoleAsync(AppRoles.Yonetici);
        var assigned = courses.SelectMany(c => c.Assignments).ToLookup(a => a.UserId, a => a.CourseId);
        var studentPlaces = students.ToDictionary(s => s.Id, s => s.InstitutionId!.Value);
        var users = await db.Users.Where(u => u.InstitutionId == null).ToListAsync();
        foreach (var user in users)
            if (admins.Contains(user.Id)) user.HostInstitutionId ??= main;
            else user.InstitutionId = user.StudentId is { } id && studentPlaces.TryGetValue(id, out var place) ? place : Common(assigned[user.Id], main);

        // Şablon: kullanıldığı sınavların kurumu
        var userPlaces = users.ToDictionary(u => u.Id, u => u.InstitutionId ?? main);
        var usedIn = (await db.Exams.Where(e => e.FormTemplateId != null).Select(e => new { Id = e.FormTemplateId!.Value, e.CourseId }).ToListAsync()).ToLookup(x => x.Id, x => x.CourseId);
        foreach (var template in await db.FormTemplates.Where(t => t.InstitutionId == null).ToListAsync())
            template.InstitutionId = Common(usedIn[template.Id], userPlaces.GetValueOrDefault(template.CreatedById ?? "", main));

        // Konu ve öğrenci listesinin sahibi: konuyu sınavında kullanan tek kişi, yoksa dersin tek öğretim elemanı.
        // İkisi de değilse sahipsiz kalır ve eskisi gibi dersin bütün öğretim elemanları görür.
        var teachers = await InRoleAsync(AppRoles.OgretimElemani);
        teachers.IntersectWith(users.Where(u => u.IsActive).Select(u => u.Id));
        var teacherOf = courses.ToDictionary(c => c.Id, c => c.Assignments.Select(a => a.UserId).Where(teachers.Contains).ToList() is [var only] ? only : null);
        var topicUsers = (await db.ExamQuestionTopics.Where(q => q.Exam.CreatedById != null).Select(q => new { q.TopicId, q.Exam.CreatedById }).Distinct().ToListAsync())
            .ToLookup(x => x.TopicId, x => x.CreatedById!);
        foreach (var topic in await db.CourseTopics.Where(t => t.OwnerId == null).ToListAsync())
            topic.OwnerId = topicUsers[topic.Id].ToList() switch { [] => teacherOf.GetValueOrDefault(topic.CourseId), [var user] => user, _ => null };
        foreach (var row in await db.CourseStudents.Where(s => s.OwnerId == null).ToListAsync()) row.OwnerId = teacherOf.GetValueOrDefault(row.CourseId);
        await db.SaveChangesAsync();

        // İşlem kayıtları: tek kurum varsa hepsi onundur; birden çoksa işlemi yapanın, etkilenen kullanıcının veya dersin kurumu
        foreach (var id in institutions.Select(i => i.Id))
            await db.AuditLogs.Where(l => l.InstitutionId == null && (institutions.Count == 1
                    || db.Users.Any(u => u.InstitutionId == id && (u.Id == l.UserId || (l.EntityName == nameof(ApplicationUser) && u.Id == l.EntityId)))
                    || (l.EntityName == nameof(Course) && db.Courses.Any(c => c.InstitutionId == id && c.Id.ToString() == l.EntityId))))
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.InstitutionId, id));
    }
}

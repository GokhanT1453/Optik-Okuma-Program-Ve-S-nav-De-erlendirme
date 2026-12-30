using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Bir derste, artık o dersin öğretim elemanı olmayan birinin sınavları, konuları ve öğrenci listesi.</summary>
/// <param name="Reason">Sahibinin onları neden açamadığı.</param>
/// <param name="Teachers">Derse atanmış etkin öğretim elemanları.</param>
public sealed record HandoverItem(int CourseId, string Code, string Name, string Term, string? OwnerId, string OwnerName, string Reason,
    int ExamCount, int TopicCount, int StudentCount, List<string> Teachers);

/// <summary>Devralabilecek öğretim elemanı ve atandığı dersler.</summary>
public sealed record HandoverTeacher(string Id, string FullName, List<int> CourseIds);

/// <summary>
/// Sınav devri. Öğretim elemanı yalnızca kendi sınavlarını gördüğü için, dersten çıkarılan, pasifleşen veya yönetici olan
/// birinin sınavlarını hiçbir öğretim elemanı açamaz; yönetici bunları dersin yeni öğretim elemanına devreder. Yönetici sınavların kendisini
/// görmez, yalnızca sayısını.
/// </summary>
public class HandoverService(ApplicationDbContext db, CourseAccessService access, AuditService audit)
{
    /// <summary>Yöneticinin kurumundaki etkin öğretim elemanları.</summary>
    public Task<List<HandoverTeacher>> TeachersAsync(ClaimsPrincipal admin) => access.StaffOf(admin, AppRoles.OgretimElemani).OrderBy(u => u.FullName)
        .Select(u => new HandoverTeacher(u.Id, u.FullName, u.CourseAssignments.Select(a => a.CourseId).ToList())).ToListAsync();

    /// <summary>Yöneticinin kurumunda devredilmeyi bekleyenler, derse ve sahibine göre.</summary>
    public async Task<List<HandoverItem>> WaitingAsync(ClaimsPrincipal admin)
    {
        var courses = access.Courses(admin);
        var teachers = access.ActiveUsersIn(AppRoles.OgretimElemani);
        var working = db.CourseAssignments.Where(a => teachers.Any(t => t.Id == a.UserId));

        var exams = await db.Exams.Where(e => courses.Any(c => c.Id == e.CourseId) && !working.Any(a => a.CourseId == e.CourseId && a.UserId == e.CreatedById))
            .GroupBy(e => new { e.CourseId, OwnerId = e.CreatedById }).Select(g => new { g.Key.CourseId, g.Key.OwnerId, Count = g.Count() }).ToListAsync();
        // Sahibi yazılmamış konu ve satırlar dersin bütün öğretim elemanlarına zaten açıktır.
        var topics = await db.CourseTopics.Where(t => t.OwnerId != null && courses.Any(c => c.Id == t.CourseId) && !working.Any(a => a.CourseId == t.CourseId && a.UserId == t.OwnerId))
            .GroupBy(t => new { t.CourseId, t.OwnerId }).Select(g => new { g.Key.CourseId, g.Key.OwnerId, Count = g.Count() }).ToListAsync();
        var students = await db.CourseStudents.Where(s => s.OwnerId != null && courses.Any(c => c.Id == s.CourseId) && !working.Any(a => a.CourseId == s.CourseId && a.UserId == s.OwnerId))
            .GroupBy(s => new { s.CourseId, s.OwnerId }).Select(g => new { g.Key.CourseId, g.Key.OwnerId, Count = g.Count() }).ToListAsync();
        var keys = exams.Concat(topics).Concat(students).Select(x => (x.CourseId, x.OwnerId)).Distinct().ToList();
        if (keys.Count == 0) return [];

        var courseOf = (await access.ListAsync(courses, admin)).ToDictionary(c => c.Id);
        var ownerIds = keys.Select(k => k.OwnerId).OfType<string>().Distinct().ToList();
        var owners = await db.Users.Where(u => ownerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
        var active = await teachers.Where(t => ownerIds.Contains(t.Id)).Select(t => t.Id).ToHashSetAsync();
        return keys.Select(k =>
            {
                var course = courseOf[k.CourseId];
                var owner = k.OwnerId is null ? null : owners.GetValueOrDefault(k.OwnerId);
                var reason = owner is null ? "hesabı bulunamadı" : active.Contains(owner.Id) ? "bu derse atanmış değil" : owner.IsActive ? "öğretim elemanı değil" : "hesabı pasif";
                int Count(IEnumerable<int> counts) => counts.FirstOrDefault();
                return new HandoverItem(course.Id, course.Code, course.Name, course.Term, k.OwnerId, owner?.FullName ?? "Bilinmiyor", reason,
                    Count(exams.Where(x => x.CourseId == k.CourseId && x.OwnerId == k.OwnerId).Select(x => x.Count)),
                    Count(topics.Where(x => x.CourseId == k.CourseId && x.OwnerId == k.OwnerId).Select(x => x.Count)),
                    Count(students.Where(x => x.CourseId == k.CourseId && x.OwnerId == k.OwnerId).Select(x => x.Count)),
                    course.Teachers);
            })
            .OrderByDescending(i => i.Term, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal).ThenBy(i => i.OwnerName, StringComparer.Ordinal).ToList();
    }

    /// <summary>Sınavları, konuları ve öğrenci listesini öğretim elemanına geçirir; derse atanmamışsa atar.</summary>
    /// <returns>Kayıtlar yöneticinin kurumunda değilse veya öğretim elemanı uygun değilse null.</returns>
    public async Task<OperationResult?> TransferAsync(ClaimsPrincipal admin, int courseId, string? ownerId, string? teacherId)
    {
        if (string.IsNullOrEmpty(ownerId)) ownerId = null;
        var course = await access.Courses(admin).FirstOrDefaultAsync(c => c.Id == courseId);
        var teacher = await access.StaffOf(admin, AppRoles.OgretimElemani).FirstOrDefaultAsync(u => u.Id == teacherId);
        if (course is null || teacher is null) return null;
        // Görevinin başındaki bir öğretim elemanının sınavları elinden alınamaz.
        if (!(await WaitingAsync(admin)).Any(i => i.CourseId == courseId && i.OwnerId == ownerId))
            return OperationResult.Warn("Bu sınavlar devredilmeyi beklemiyor; sayfa yenilendi.");

        await using var transaction = await db.Database.BeginTransactionAsync();
        var examCount = await db.Exams.Where(e => e.CourseId == courseId && e.CreatedById == ownerId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedById, teacher.Id));
        if (ownerId is not null)
        {
            await MoveTopicsAsync(courseId, ownerId, teacher.Id);
            await MoveStudentsAsync(courseId, ownerId, teacher.Id);
        }
        var assigned = await db.CourseAssignments.AnyAsync(a => a.CourseId == courseId && a.UserId == teacher.Id);
        if (!assigned)
        {
            db.CourseAssignments.Add(new CourseAssignment { CourseId = courseId, UserId = teacher.Id });
            audit.Add("DerseKullaniciAtandi", nameof(Course), courseId, $"{teacher.UserName} → {course.Code}");
        }
        var owner = ownerId is null ? "-" : await db.Users.Where(u => u.Id == ownerId).Select(u => u.UserName).FirstOrDefaultAsync() ?? "-";
        audit.Add("SinavlarDevredildi", nameof(Course), courseId, $"{course.Code}, {examCount} sınav: {owner} → {teacher.UserName}");
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return OperationResult.Ok($"{course.Name} dersindeki {(examCount > 0 ? $"{examCount} sınav" : "konular ve öğrenci listesi")} {teacher.FullName} adlı öğretim elemanına devredildi"
            + (assigned ? "." : "; öğretim elemanı derse de atandı."));
    }

    /// <summary>Öğretim elemanının aynı adlı konusu varsa sorular ona bağlanır, konu yinelenmez.</summary>
    private async Task MoveTopicsAsync(int courseId, string from, string to)
    {
        var topics = await db.CourseTopics.Where(t => t.CourseId == courseId && (t.OwnerId == from || t.OwnerId == to || t.OwnerId == null)).ToListAsync();
        foreach (var topic in topics.Where(t => t.OwnerId == from).ToList())
        {
            var twin = topics.FirstOrDefault(t => t.OwnerId != from && ExamNaming.SameName(t.Name, topic.Name));
            if (twin is null)
            {
                topic.OwnerId = to;
                continue;
            }
            await db.ExamQuestionTopics.Where(q => q.TopicId == topic.Id).ExecuteUpdateAsync(s => s.SetProperty(q => q.TopicId, twin.Id));
            db.CourseTopics.Remove(topic);
        }
    }

    /// <summary>Öğrenci iki listede de varsa öğretim elemanının kendi satırı kalır; şubesi yazılı değilse eskisinden alınır.</summary>
    private async Task MoveStudentsAsync(int courseId, string from, string to)
    {
        var rows = await db.CourseStudents.Where(s => s.CourseId == courseId && (s.OwnerId == from || s.OwnerId == to || s.OwnerId == null)).ToListAsync();
        foreach (var row in rows.Where(s => s.OwnerId == from).ToList())
        {
            var twin = rows.FirstOrDefault(s => s.OwnerId != from && s.StudentId == row.StudentId);
            if (twin is null)
            {
                row.OwnerId = to;
                continue;
            }
            twin.Section ??= row.Section;
            db.CourseStudents.Remove(row);
        }
    }
}

using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Kesinleşen sınavın ortalaması; farklı toplam puanlar karşılaştırılabilsin diye yüzde olarak.</summary>
public sealed record ExamAverage(int ExamId, string Course, ExamType Type, string Title, DateTime Date, double Rate);

/// <summary>Panel: kullanıcının erişebildiği ders ve sınavların özeti, bekleyen işler.</summary>
public class Dashboard
{
    public int CourseCount { get; set; }
    public int PendingReviewCount { get; set; }
    public Dictionary<ExamStatus, int> ExamsByStatus { get; set; } = [];
    public List<Exam> RecentExams { get; set; } = [];

    /// <summary>Son kesinleşen sınavların ortalamaları (panel grafiği).</summary>
    public List<ExamAverage> RecentAverages { get; set; } = [];
}

/// <summary>Yöneticinin paneli, kendi kurumu için: hesaplar, dersler ve bekleyen işler. Sınavların yalnızca sayısı vardır.</summary>
public class AdminDashboard
{
    public string Institution { get; set; } = "";

    /// <summary>Bu kuruma katılmak isteyen yöneticiler.</summary>
    public List<ApplicationUser> Requests { get; set; } = [];
    public List<HandoverItem> Handover { get; set; } = [];
    public int TeacherCount { get; set; }
    public int StudentCount { get; set; }
    public int CourseCount { get; set; }

    /// <summary>Etkin bir öğretim elemanı atanmamış dersler.</summary>
    public List<CourseListItem> WithoutTeacher { get; set; } = [];
    public List<AuditLog> RecentLogs { get; set; } = [];
}

public class DashboardService(ApplicationDbContext db, CourseAccessService access, InstitutionService institutions, HandoverService handover)
{
    public async Task<Dashboard> BuildAsync(ClaimsPrincipal user)
    {
        var exams = access.Exams(user);
        return new Dashboard
        {
            CourseCount = await access.Courses(user).CountAsync(),
            ExamsByStatus = await exams.GroupBy(e => e.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count),
            PendingReviewCount = await db.StudentExamPapers.CountAsync(p => p.Status == PaperStatus.KontrolGerekli && exams.Any(e => e.Id == p.ExamId)),
            RecentExams = await exams.Include(e => e.Course).OrderByDescending(e => e.CreatedAt).Take(8).ToListAsync(),
            RecentAverages = await access.ReportableExams(user)
                .Where(e => e.Status == ExamStatus.Kesinlesti && db.ExamResults.Any(r => r.ExamId == e.Id))
                .OrderByDescending(e => e.ExamDate).ThenByDescending(e => e.Id).Take(6)
                .Select(e => new ExamAverage(e.Id, e.Course.Name, e.ExamType, e.Title, e.ExamDate,
                    100 * db.ExamResults.Where(r => r.ExamId == e.Id).Average(r => r.Score) / e.TotalPoints))
                .ToListAsync()
        };
    }

    /// <returns>Yönetici kurumunu henüz seçmediyse null.</returns>
    public async Task<AdminDashboard?> BuildAdminAsync(ClaimsPrincipal admin)
    {
        if (await access.InstitutionAsync(admin) is not { } institution) return null;
        return new AdminDashboard
        {
            Institution = institution.Name,
            Requests = await institutions.RequestsAsync(institution.Id),
            TeacherCount = await access.StaffOf(admin, AppRoles.OgretimElemani).CountAsync(),
            StudentCount = await access.Users(admin).CountAsync(u => u.StudentId != null),
            CourseCount = await access.Courses(admin).CountAsync(),
            WithoutTeacher = await access.ListAsync(access.CoursesWithoutTeacher(admin), admin),
            Handover = await handover.WaitingAsync(admin),
            RecentLogs = await access.AuditLogs(admin).AsNoTracking().OrderByDescending(l => l.Id).Take(8).ToListAsync()
        };
    }
}

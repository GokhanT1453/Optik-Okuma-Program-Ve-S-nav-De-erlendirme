using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Öğrencinin kesinleşmiş bir sınavdaki sonucu.</summary>
public sealed record MyResult(int PaperId, string Course, ExamType Type, string Title, DateTime Date, double Score, double TotalPoints);

/// <summary>Öğrencinin kendi kesinleşmiş sonuçları. Hangi öğrenci olduğu yalnızca hesabın bağlı olduğu kayıttan gelir.</summary>
public class StudentResultService(ApplicationDbContext db, ReportService reports)
{
    /// <summary>Öğrencinin hesabı ve öğrenci kaydı; hesap pasifse null.</summary>
    public Task<ApplicationUser?> AccountAsync(ClaimsPrincipal user)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        return db.Users.AsNoTracking().Include(u => u.Student).FirstOrDefaultAsync(u => u.Id == userId && u.IsActive);
    }

    public Task<List<MyResult>> ListAsync(int studentId) => Papers(studentId).OrderByDescending(p => p.Exam.ExamDate).ThenByDescending(p => p.Id)
        .Select(p => new MyResult(p.Id, p.Exam.Course.Name, p.Exam.ExamType, p.Exam.Title, p.Exam.ExamDate, p.Result!.Score, p.Exam.TotalPoints))
        .ToListAsync();

    /// <returns>Kâğıt bu öğrencinin değilse veya sonucu kesinleşmediyse null.</returns>
    public async Task<StudentReport?> ReportAsync(int studentId, int paperId)
    {
        var paper = await Papers(studentId).Include(p => p.Exam.Course).AsNoTracking().FirstOrDefaultAsync(p => p.Id == paperId);
        return paper is null ? null : await reports.BuildStudentAsync(paper.Exam, paperId);
    }

    private IQueryable<StudentExamPaper> Papers(int studentId) =>
        db.StudentExamPapers.Where(p => p.StudentId == studentId && p.Result != null && p.Exam.Status == ExamStatus.Kesinlesti);
}

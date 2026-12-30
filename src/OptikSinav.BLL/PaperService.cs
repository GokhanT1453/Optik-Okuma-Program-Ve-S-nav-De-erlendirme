using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

public sealed record PaperCounts(int Total, int Pending);

/// <summary>Okutma ekranının yanında gösterilenler: kaç kâğıt okundu, kaçı kontrol bekliyor ve son okunanlar.</summary>
public sealed record ScanProgress(int PaperCount, int PendingCount, List<StudentExamPaper> Recent);

/// <summary>
/// Okutulmuş öğrenci kâğıtlarını bulma. Kâğıdı okuma, düzeltme ve silme <see cref="ExamProcessingService"/>'tedir. Sınavı
/// alan yöntemlerde sınavın kullanıcıya açık olduğunu çağıran denetler (<see cref="ExamService"/>).
/// </summary>
public class PaperService(ApplicationDbContext db, CourseAccessService access)
{
    /// <summary>Kâğıt ve puanı; sınavda böyle bir kâğıt yoksa null.</summary>
    public Task<StudentExamPaper?> FindAsync(int examId, int paperId) =>
        db.StudentExamPapers.AsNoTracking().Include(p => p.Result).FirstOrDefaultAsync(p => p.Id == paperId && p.ExamId == examId);

    /// <summary>Kâğıdın son okutulan görüntüsü; elle girildiyse null.</summary>
    public async Task<string?> LatestImageIdAsync(int paperId) =>
        ScanImageStore.ImageIdFromPath(await db.ScanRecords.Where(s => s.PaperId == paperId && s.ImagePath != null)
            .OrderByDescending(s => s.Id).Select(s => s.ImagePath).FirstOrDefaultAsync());

    /// <summary>Aynı görüntüden daha önce kaydedilmiş kâğıt.</summary>
    public Task<int?> FindBySourceAsync(int examId, string hash) =>
        db.StudentExamPapers.Where(p => p.ExamId == examId && p.SourceHash == hash).Select(p => (int?)p.Id).FirstOrDefaultAsync();

    /// <summary>Sınavda eksik bilgisi yazılmayı bekleyen ilk 100 kâğıt.</summary>
    public Task<List<int>> PendingAsync(int examId) =>
        db.StudentExamPapers.Where(p => p.ExamId == examId && p.Status == PaperStatus.KontrolGerekli)
            .OrderBy(p => p.Id).Select(p => p.Id).Take(100).ToListAsync();

    /// <summary>Kontrol kuyruğu: kullanıcının sınavlarında kimliği okunamayan, belirsiz işaretli veya mükerrer kâğıtlar.</summary>
    public Task<List<StudentExamPaper>> ReviewQueueAsync(ClaimsPrincipal user)
    {
        var exams = access.Exams(user);
        return db.StudentExamPapers.Include(p => p.Exam).ThenInclude(e => e.Course)
            .Where(p => p.Status == PaperStatus.KontrolGerekli && exams.Any(e => e.Id == p.ExamId))
            .OrderBy(p => p.ExamId).ThenBy(p => p.Id).AsNoTracking().ToListAsync();
    }

    /// <summary>Verilen sınavların kâğıt sayıları; hiç kâğıdı olmayan sınav sonuçta yer almaz.</summary>
    public Task<Dictionary<int, PaperCounts>> CountsAsync(IReadOnlyCollection<int> examIds) =>
        db.StudentExamPapers.Where(p => examIds.Contains(p.ExamId)).GroupBy(p => p.ExamId)
            .Select(g => new { g.Key, Total = g.Count(), Pending = g.Count(p => p.Status == PaperStatus.KontrolGerekli) })
            .ToDictionaryAsync(x => x.Key, x => new PaperCounts(x.Total, x.Pending));

    public async Task<ScanProgress> ProgressAsync(int examId)
    {
        var counts = (await CountsAsync([examId])).GetValueOrDefault(examId) ?? new PaperCounts(0, 0);
        return new ScanProgress(counts.Total, counts.Pending, await db.StudentExamPapers.Include(p => p.Result)
            .Where(p => p.ExamId == examId).OrderByDescending(p => p.Id).Take(5).AsNoTracking().ToListAsync());
    }
}

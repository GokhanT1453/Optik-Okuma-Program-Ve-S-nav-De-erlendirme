using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Analysis;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

public sealed record PaperInfo(int Id, string StudentNumber, string StudentName, double Score, string Answers, string? ImageId, char? Booklet = null);

public sealed record SimilarityReport(Exam Exam, IReadOnlyDictionary<int, PaperInfo> Papers, IReadOnlyList<PairSimilarity> Pairs, int PendingReview)
{
    public IReadOnlyList<PairSimilarity> Flagged { get; } = Pairs.Where(p => p.Level != SimilarityLevel.Olagan).ToList();
    public IReadOnlyList<IReadOnlyList<int>> Groups { get; } =
        SimilarityAnalysis.Groups(Pairs.Where(p => p.Level != SimilarityLevel.Olagan)).Where(g => g.Count > 2).ToList();

    /// <summary>Birlikte karşılaştırılan en küçük grup: çok kitapçıklı sınavda yalnızca aynı kitapçığı alanlar karşılaştırılır.</summary>
    public int SmallestGroup { get; } = Papers.Count == 0 ? 0 : Papers.Values.GroupBy(p => p.Booklet).Min(g => g.Count());

    /// <summary>Küçük sınıfta çeldiricilerin ne kadar çekici olduğu iyi kestirilemez.</summary>
    public bool SmallClass => SmallestGroup < 10;
}

/// <summary>İki kâğıdın yan yana karşılaştırması. Cancelled: iptal edilen (karşılaştırmaya girmeyen) sorular.</summary>
public sealed record PaperComparison(Exam Exam, string Key, IReadOnlySet<int> Cancelled, PaperInfo A, PaperInfo B, PairSimilarity Pair);

/// <summary>Bir sınavın puanlanmış kâğıtlarını <see cref="SimilarityAnalysis"/> ile karşılaştırır. Sonuç saklanmaz, her açılışta hesaplanır.</summary>
public class SimilarityService(ApplicationDbContext db)
{
    public async Task<SimilarityReport> BuildAsync(Exam exam)
    {
        var (keys, papers) = await LoadAsync(exam);
        var pairs = Analyze(exam, keys, papers);
        var pending = await db.StudentExamPapers.CountAsync(p => p.ExamId == exam.Id && p.Status == PaperStatus.KontrolGerekli);
        return new SimilarityReport(exam, papers.ToDictionary(p => p.Id), pairs, pending);
    }

    /// <summary>Seçilen iki kâğıt. Olasılık sınıfın tümüne göre hesaplandığı için bütün kâğıtlar yüklenir.</summary>
    public async Task<PaperComparison?> CompareAsync(Exam exam, int paperA, int paperB)
    {
        var (keys, papers) = await LoadAsync(exam);
        var pair = Analyze(exam, keys, papers).FirstOrDefault(p => (p.PaperA == paperA && p.PaperB == paperB) || (p.PaperA == paperB && p.PaperB == paperA));
        if (pair is null) return null;

        async Task<PaperInfo> WithImage(int id)
        {
            var path = await db.ScanRecords.Where(s => s.PaperId == id && s.ImagePath != null)
                .OrderByDescending(s => s.Id).Select(s => s.ImagePath).FirstOrDefaultAsync();
            return papers.First(p => p.Id == id) with { ImageId = ScanImageStore.ImageIdFromPath(path) };
        }
        var info = await WithImage(paperA);
        var (key, cancelled) = keys[info.Booklet ?? Booklets.First];
        return new PaperComparison(exam, key, cancelled, info, await WithImage(paperB), pair);
    }

    /// <summary>Yalnızca aynı kitapçığı alan öğrenciler karşılaştırılır; iptal edilen sorular hesaba katılmaz.</summary>
    private static List<PairSimilarity> Analyze(Exam exam, Dictionary<char, (string Key, HashSet<int> Cancelled)> keys, List<PaperInfo> papers)
    {
        var groups = papers.GroupBy(p => p.Booklet ?? Booklets.First).Where(g => keys.ContainsKey(g.Key)).ToList();
        var totalPairs = groups.Sum(g => g.Count() * (g.Count() - 1) / 2);
        return groups.SelectMany(g =>
            {
                var (key, cancelled) = keys[g.Key];
                string Mask(string answers) => cancelled.Count == 0 ? answers
                    : string.Concat(answers.Select((c, i) => cancelled.Contains(i + 1) ? BLL.Scoring.AnswerSheetParser.BlankChar : c));
                return SimilarityAnalysis.Analyze(key, g.Select(p => new PaperAnswers(p.Id, Mask(p.Answers))).ToList(), exam.OptionCount, totalPairs);
            })
            .OrderByDescending(p => p.Level).ThenBy(p => p.PValue).ThenByDescending(p => p.SameWrong).ThenByDescending(p => p.Same)
            .ToList();
    }

    private async Task<(Dictionary<char, (string Key, HashSet<int> Cancelled)> Keys, List<PaperInfo> Papers)> LoadAsync(Exam exam)
    {
        var questions = await db.ExamQuestions.Where(q => q.ExamId == exam.Id).OrderBy(q => q.Number)
            .Select(q => new { q.Booklet, q.Number, q.CorrectOption, q.IsCancelled }).ToListAsync();
        var keys = questions.GroupBy(q => q.Booklet).ToDictionary(g => g.Key,
            g => (string.Concat(g.Select(q => q.CorrectOption)), g.Where(q => q.IsCancelled).Select(q => q.Number).ToHashSet()));
        var papers = await db.ExamResults.Where(r => r.ExamId == exam.Id).OrderBy(r => r.PaperId)
            .Select(r => new PaperInfo(r.PaperId,
                (r.Paper.Student != null ? r.Paper.Student.StudentNumber : r.Paper.ReadStudentNumber) ?? "",
                (r.Paper.Student != null ? r.Paper.Student.FullName : r.Paper.ReadStudentName) ?? "",
                r.Score, r.Paper.RawAnswers, null, r.Paper.Booklet))
            .ToListAsync();
        return (keys, papers);
    }
}

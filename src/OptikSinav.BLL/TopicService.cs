using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Analysis;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Raporda bir konu: hangi sorular, sınıfın başarısı ve düzeylere göre öğrenci sayısı.</summary>
public sealed record TopicSummary(int Id, string Name, IReadOnlyList<int> Questions, TopicScore Class, int GoodStudents, int WeakStudents)
{
    public bool FewQuestions => Questions.Count < TopicAnalysis.FewQuestions;
}

/// <summary>Öğrencinin konu bazlı sonuçları (konu kimliğine göre).</summary>
public sealed record StudentTopics(int PaperId, string StudentNumber, string StudentName, double Score,
    IReadOnlyDictionary<int, TopicScore> Topics);

/// <param name="UnmappedPapers">Kitapçığının soru sırası girilmediği için konu analizine giremeyen kâğıtlar.</param>
public sealed record TopicReport(IReadOnlyList<TopicSummary> Topics, IReadOnlyList<StudentTopics> Students, int UngroupedQuestions, int UnmappedPapers = 0)
{
    public bool HasTopics => Topics.Count > 0;
}

/// <summary>Sınav sorularını konulara gruplama ekranı.</summary>
/// <param name="Key">A kitapçığının cevap anahtarı; gruplar onun soru numaralarıyla kurulur.</param>
/// <param name="Assignments">Soru numarası → konu.</param>
public sealed record QuestionGroups(Exam Exam, string Key, List<CourseTopic> Topics, Dictionary<int, int> Assignments);

/// <summary>Ders konuları, sorunun konuya bağlanması ve konu bazlı başarı raporu. Her öğretim elemanının konu listesi ayrıdır.</summary>
public class TopicService(ApplicationDbContext db, CourseAccessService access, AuditService audit)
{
    public Task<CourseTopic?> FindAsync(ClaimsPrincipal user, int id) => access.CourseTopics(user).FirstOrDefaultAsync(t => t.Id == id);

    /// <returns>Ad zaten aynıysa null.</returns>
    public async Task<OperationResult?> RenameAsync(ClaimsPrincipal user, CourseTopic topic, string? name)
    {
        var clean = ExamNaming.Clean(name);
        if (clean.Length is 0 or > TopicListParser.MaxNameLength) return OperationResult.Fail("Konu adı 1-150 karakter olmalı.");
        var others = await access.CourseTopics(user).Where(t => t.CourseId == topic.CourseId && t.Id != topic.Id).Select(t => t.Name).ToListAsync();
        if (others.Any(n => ExamNaming.SameName(n, clean))) return OperationResult.Fail("Bu adla başka bir konu var.");
        if (clean == topic.Name) return null;

        audit.Add("KonuAdiDegisti", nameof(CourseTopic), topic.Id, $"{topic.Name} → {clean}");
        topic.Name = clean;
        await db.SaveChangesAsync();
        return OperationResult.Ok("Konu adı değiştirildi.");
    }

    public async Task<OperationResult> DeleteAsync(CourseTopic topic)
    {
        var used = await db.ExamQuestionTopics.CountAsync(q => q.TopicId == topic.Id);
        db.CourseTopics.Remove(topic);
        audit.Add("KonuSilindi", nameof(CourseTopic), topic.Id, $"{topic.Name} ({used} soru grubundan çıktı)");
        await db.SaveChangesAsync();
        return OperationResult.Ok(used == 0 ? "Konu silindi." : $"Konu silindi; bağlı {used} soru gruptan çıktı.");
    }

    public async Task<QuestionGroups> GroupsAsync(ClaimsPrincipal user, Exam exam) => new(exam,
        await db.AnswerKeys.Where(k => k.ExamId == exam.Id && k.Booklet == Booklets.First).OrderByDescending(k => k.Version).Select(k => k.Answers).FirstOrDefaultAsync() ?? "",
        await access.CourseTopics(user).Where(t => t.CourseId == exam.CourseId).OrderBy(t => t.SortOrder).AsNoTracking().ToListAsync(),
        await db.ExamQuestionTopics.Where(q => q.ExamId == exam.Id).ToDictionaryAsync(q => q.QuestionNumber, q => q.TopicId));

    /// <summary>Öğretim elemanının dersteki konuları ve sahipsiz eski konular.</summary>
    private IQueryable<CourseTopic> Of(int courseId, string? ownerId) =>
        db.CourseTopics.Where(t => t.CourseId == courseId && (t.OwnerId == null || t.OwnerId == ownerId));

    /// <summary>Listedeki yeni konuları öğretim elemanının listesine ekler; var olanlar yinelenmez. Dönen sözlük: konu adı satırı → konu.</summary>
    public async Task<(IReadOnlyList<CourseTopic> Topics, int Added)> AddAsync(int courseId, string? ownerId, IReadOnlyList<TopicLine> lines)
    {
        var existing = await Of(courseId, ownerId).OrderBy(t => t.SortOrder).ToListAsync();
        var order = existing.Count == 0 ? 0 : existing.Max(t => t.SortOrder);
        var added = 0;
        var result = new List<CourseTopic>(lines.Count);
        foreach (var line in lines)
        {
            var topic = existing.Find(t => ExamNaming.SameName(t.Name, line.Name));
            if (topic is null)
            {
                topic = new CourseTopic { CourseId = courseId, OwnerId = ownerId, Name = line.Name, SortOrder = ++order };
                existing.Add(topic);
                db.CourseTopics.Add(topic);
                added++;
            }
            result.Add(topic);
        }
        if (added > 0) audit.Add("KonularEklendi", nameof(Course), courseId, $"{added} konu: {string.Join(", ", result.Select(t => t.Name))}");
        await db.SaveChangesAsync();
        return (result, added);
    }

    /// <summary>Metin kutusu ve dosyadan gelen konu satırları birlikte.</summary>
    /// <exception cref="InvalidOperationException">Dosya okunamadığında.</exception>
    public static IReadOnlyList<TopicLine> ReadLines(string? text, UploadedFile? file)
    {
        var rows = TopicListParser.SplitText(text).ToList();
        var lines = TopicListParser.Parse(rows).ToList();
        if (file is null) return lines;
        foreach (var line in TopicListParser.Parse(ListFileReader.Read(file, TopicListParser.SplitText).FirstOrDefault()?.Rows ?? []))
        {
            var i = lines.FindIndex(l => ExamNaming.SameName(l.Name, line.Name));
            if (i < 0) lines.Add(line);
            else lines[i] = lines[i] with { Questions = lines[i].Questions.Union(line.Questions).Order().ToList() };
        }
        return lines;
    }

    /// <summary>
    /// Soru gruplarını kaydeder. <paramref name="assignments"/>: ekrandaki "soru:konu" listesi; <paramref name="lines"/>:
    /// yüklenen konular (soru numarası yazılmışsa ekrandaki seçimin yerine geçer).
    /// </summary>
    public async Task<OperationResult> SaveGroupsAsync(Exam exam, IReadOnlyDictionary<int, int> assignments, IReadOnlyList<TopicLine> lines)
    {
        if (exam.QuestionCount is not > 0) return OperationResult.Fail("Önce cevap anahtarını okutun; soru sayısı oradan belirlenir.");
        var count = exam.QuestionCount.Value;

        var (topics, added) = await AddAsync(exam.CourseId, exam.CreatedById, lines);
        var valid = await Of(exam.CourseId, exam.CreatedById).Select(t => t.Id).ToHashSetAsync();
        var wanted = assignments.Where(a => a.Key >= 1 && a.Key <= count && valid.Contains(a.Value)).ToDictionary(a => a.Key, a => a.Value);

        var outside = 0;
        for (var i = 0; i < lines.Count; i++)
            foreach (var q in lines[i].Questions)
                if (q <= count) wanted[q] = topics[i].Id;
                else outside++;

        var current = await db.ExamQuestionTopics.Where(q => q.ExamId == exam.Id).ToListAsync();
        foreach (var row in current)
        {
            if (!wanted.Remove(row.QuestionNumber, out var topicId)) db.ExamQuestionTopics.Remove(row);
            else row.TopicId = topicId;
        }
        db.ExamQuestionTopics.AddRange(wanted.Select(w => new ExamQuestionTopic { ExamId = exam.Id, QuestionNumber = w.Key, TopicId = w.Value }));

        var changed = db.ChangeTracker.Entries<ExamQuestionTopic>().Any(e => e.State != EntityState.Unchanged);
        if (changed) audit.Add("SoruGruplariKaydedildi", nameof(Exam), exam.Id);
        await db.SaveChangesAsync();

        var grouped = await db.ExamQuestionTopics.CountAsync(q => q.ExamId == exam.Id);
        var message = (added > 0 ? $"{added} konu eklendi. " : "") + $"{count} sorunun {grouped} tanesi bir konuya bağlı.";
        if (outside > 0) return OperationResult.Warn($"{message} Listede bu sınavda olmayan {outside} soru numarası vardı; atlandı (sınav {count} soru).");
        return OperationResult.Ok(message);
    }

    /// <summary>"1:5,2:5" biçimindeki ekran seçimi; bozuk parçalar yok sayılır.</summary>
    public static IReadOnlyDictionary<int, int> ParseAssignments(string? text)
    {
        var result = new Dictionary<int, int>();
        foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split(':');
            if (pair.Length == 2 && int.TryParse(pair[0], out var question) && int.TryParse(pair[1], out var topic)) result[question] = topic;
        }
        return result;
    }

    /// <summary>
    /// Puanlanmış kâğıtların konu bazlı başarısı. Sonuçları değiştirmez, yalnızca hesaplar. Konular A kitapçığının soru
    /// numaralarına bağlıdır; diğer kitapçıkların soruları <see cref="BookletOrder"/> ile A'daki numaraya çevrilir.
    /// </summary>
    public async Task<TopicReport> BuildReportAsync(Exam exam)
    {
        var count = exam.QuestionCount ?? 0;
        var map = await db.ExamQuestionTopics.Where(q => q.ExamId == exam.Id && q.QuestionNumber <= count)
            .Select(q => new { q.QuestionNumber, q.TopicId, q.Topic.Name, q.Topic.SortOrder })
            .ToListAsync();
        if (map.Count == 0) return new TopicReport([], [], count);

        var topicOf = map.ToDictionary(m => m.QuestionNumber, m => m.TopicId);
        var papers = await db.ExamResults.Where(r => r.ExamId == exam.Id)
            .OrderByDescending(r => r.Score)
            .Select(r => new
            {
                r.PaperId,
                r.Score,
                r.Paper.Booklet,
                Number = r.Paper.Student != null ? r.Paper.Student.StudentNumber : r.Paper.ReadStudentNumber,
                Name = r.Paper.Student != null ? r.Paper.Student.FullName : r.Paper.ReadStudentName
            })
            .ToListAsync();
        var answers = (await db.StudentAnswers.Where(a => a.Paper.ExamId == exam.Id)
                .Select(a => new { a.PaperId, a.QuestionNumber, a.Evaluation }).ToListAsync())
            .ToLookup(a => a.PaperId);

        var order = BookletOrder.Of(exam);
        var students = papers.Select(p => new StudentTopics(p.PaperId, p.Number ?? "", p.Name ?? "", p.Score,
            TopicAnalysis.Score(topicOf, answers[p.PaperId].Select(a => (order.ToFirst(p.Booklet, a.QuestionNumber) ?? 0, a.Evaluation))))).ToList();
        var unmapped = exam.BookletCount < 2 ? 0 : papers.Count(p => p.Booklet is { } b && !order.IsKnown(b));

        var topics = map.GroupBy(m => new { m.TopicId, m.Name, m.SortOrder }).OrderBy(g => g.Key.SortOrder).Select(g =>
        {
            var scores = students.Select(s => s.Topics.GetValueOrDefault(g.Key.TopicId)).OfType<TopicScore>().ToList();
            return new TopicSummary(g.Key.TopicId, g.Key.Name, g.Select(m => m.QuestionNumber).Order().ToList(),
                new TopicScore(g.Key.TopicId, scores.Sum(s => s.Correct), scores.Sum(s => s.Wrong), scores.Sum(s => s.Blank)),
                scores.Count(s => s.Level == TopicLevel.Iyi), scores.Count(s => s.Level == TopicLevel.Calismali));
        }).ToList();

        return new TopicReport(topics, students, count - map.Count, unmapped);
    }

    /// <summary>1,2,3,7 → "1-3, 7".</summary>
    public static string FormatQuestions(IReadOnlyList<int> numbers)
    {
        var parts = new List<string>();
        for (var i = 0; i < numbers.Count; i++)
        {
            var start = numbers[i];
            while (i + 1 < numbers.Count && numbers[i + 1] == numbers[i] + 1) i++;
            parts.Add(numbers[i] == start ? $"{start}" : $"{start}-{numbers[i]}");
        }
        return string.Join(", ", parts);
    }
}

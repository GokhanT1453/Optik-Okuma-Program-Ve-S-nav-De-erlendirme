using System.Security.Claims;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

public sealed record StudentRow(int Rank, string StudentNumber, string StudentName, int Correct, int Wrong, int Blank, double Net, double Score, int PaperId,
    char? Booklet = null, string? Section = null);

/// <summary>Öğrenci karnesi: sınav sonucu, konu bazlı başarısı ve soru soru cevapları.</summary>
public sealed record StudentReport(ExamReport Report, StudentRow Row, StudentTopics? Topics, IReadOnlyList<StudentAnswer> Answers)
{
    /// <summary>Konunun, öğrencinin kendi kitapçığındaki soru numaraları.</summary>
    public IReadOnlyList<int> OwnNumbers(TopicSummary topic)
    {
        var order = BookletOrder.Of(Report.Exam);
        return Answers.Select(a => a.QuestionNumber).Where(n => order.ToFirst(Row.Booklet, n) is { } first && topic.Questions.Contains(first)).Order().ToList();
    }
}

/// <summary>Bir kitapçıktaki sorunun istatistiği. İptal edilen soruda doğru / yanlış / boş sayılmaz; yalnızca işaretlenen şıklar gösterilir.</summary>
public sealed record QuestionStat(
    int Number, char CorrectOption, double Points,
    int CorrectCount, int WrongCount, int BlankCount,
    IReadOnlyDictionary<char, int> OptionCounts, double SuccessRate, char Booklet = Booklets.First, bool IsCancelled = false);

/// <summary>Bütün kitapçıklar birlikte bir soru; numara A kitapçığındaki sıradır. Places: diğer kitapçıklardaki yeri ("B 12, C 3").</summary>
public sealed record SharedQuestionStat(int Number, string Places, int CorrectCount, int WrongCount, int BlankCount, double SuccessRate, bool IsCancelled);

/// <summary>Puan aralığı ve o aralığa giren öğrenci sayısı.</summary>
public sealed record ScoreBand(int From, int To, int Count);

public sealed record ExamReport(
    Exam Exam,
    IReadOnlyList<StudentRow> Students,
    IReadOnlyList<QuestionStat> Questions,
    double Average, double Median, double Max, double Min, double StdDev,
    int PendingReview)
{
    public bool IsFinal => Exam.Status == ExamStatus.Kesinlesti;

    /// <summary>Konu gruplarına göre başarı; sorular gruplanmadıysa boştur.</summary>
    public required TopicReport Topics { get; init; }

    public bool HasBooklets => Exam.BookletCount > 1;

    /// <summary>Dersin öğrenci listesinde şubeler yazılı; raporda şube sütunu görünür.</summary>
    public bool HasSections => Students.Any(s => s.Section is not null);

    /// <summary>Kitapçıkların soru sırası girildiyse bütün kitapçıkların ortak soru başarısı; değilse boştur.</summary>
    public IReadOnlyList<SharedQuestionStat> Shared { get; init; } = [];

    public IEnumerable<IGrouping<char, QuestionStat>> QuestionsByBooklet => Questions.GroupBy(q => q.Booklet).OrderBy(g => g.Key);

    /// <summary>İptal edilen sorular: "5, 12" veya "A 5, B 12".</summary>
    public string CancelledText => string.Join(", ", Questions.Where(q => q.IsCancelled).Select(q => HasBooklets ? $"{q.Booklet} {q.Number}" : $"{q.Number}"));

    /// <summary>En az doğru yapılan sorular (iptal edilenler hariç) ve grafikteki adları.</summary>
    public IReadOnlyList<(string Name, double Rate)> Hardest(int count) =>
        (Shared.Count > 0
            ? Shared.Where(q => !q.IsCancelled).Select(q => (Name: $"{q.Number}. soru{(HasBooklets ? " (A)" : "")}", Rate: q.SuccessRate, q.Number, Booklet: 'A'))
            : Questions.Where(q => !q.IsCancelled).Select(q => (Name: HasBooklets ? $"{q.Booklet} kitapçığı, {q.Number}. soru" : $"{q.Number}. soru", Rate: q.SuccessRate, q.Number, q.Booklet)))
        .OrderBy(q => q.Rate).ThenBy(q => q.Booklet).ThenBy(q => q.Number).Take(count).Select(q => (q.Name, q.Rate)).ToList();

    /// <summary>Toplam puan beş eşit aralığa bölünür. Tam sınırdaki puan alttaki aralığa girer (100 üzerinden 60 → 41-60).</summary>
    public IReadOnlyList<ScoreBand> ScoreBands()
    {
        const int bands = 5;
        var width = Exam.TotalPoints / bands;
        var counts = Students.CountBy(s => Math.Clamp((int)Math.Ceiling(Math.Round(s.Score / width, 6)) - 1, 0, bands - 1)).ToDictionary();
        return Enumerable.Range(0, bands)
            .Select(i => new ScoreBand(i == 0 ? 0 : (int)(width * i) + 1, (int)(width * (i + 1)), counts.GetValueOrDefault(i)))
            .ToList();
    }
}

/// <summary>Öğrenci bazlı ve soru bazlı raporlar ile Excel çıktısı.</summary>
public class ReportService(ApplicationDbContext db, CourseAccessService access, TopicService topics)
{
    /// <summary>Kullanıcının raporunu görebildiği sınavlar (<see cref="CourseAccessService.ReportableExams"/>).</summary>
    public Task<List<Exam>> ExamsAsync(ClaimsPrincipal user) =>
        access.ReportableExams(user).Include(e => e.Course).OrderByDescending(e => e.ExamDate).ToListAsync();

    public Task<Exam?> FindExamAsync(ClaimsPrincipal user, int id) =>
        access.ReportableExams(user).Include(e => e.Course).AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);

    public async Task<StudentReport?> BuildStudentAsync(Exam exam, int paperId)
    {
        var report = await BuildAsync(exam);
        var row = report.Students.FirstOrDefault(s => s.PaperId == paperId);
        if (row is null) return null;
        var answers = await db.StudentAnswers.Where(a => a.PaperId == paperId).OrderBy(a => a.QuestionNumber).AsNoTracking().ToListAsync();
        return new StudentReport(report, row, report.Topics.Students.FirstOrDefault(s => s.PaperId == paperId), answers);
    }

    public async Task<ExamReport> BuildAsync(Exam exam)
    {
        var rows = await db.ExamResults
            .Where(r => r.ExamId == exam.Id)
            .Select(r => new
            {
                Number = r.Paper.Student != null ? r.Paper.Student.StudentNumber : r.Paper.ReadStudentNumber,
                Name = r.Paper.Student != null ? r.Paper.Student.FullName : r.Paper.ReadStudentName,
                r.CorrectCount, r.WrongCount, r.BlankCount, r.Net, r.Score, r.PaperId, r.Paper.Booklet, r.Paper.StudentId
            })
            .ToListAsync();
        // Şube, sınavı hazırlayan öğretim elemanının listesinden gelir; sahipsiz eski satırdan ancak onda yoksa.
        var sections = (await db.CourseStudents.Where(s => s.CourseId == exam.CourseId && s.Section != null && (s.OwnerId == null || s.OwnerId == exam.CreatedById))
            .Select(s => new { s.StudentId, s.Section, s.OwnerId }).ToListAsync())
            .GroupBy(s => s.StudentId).ToDictionary(g => g.Key, g => g.OrderBy(s => s.OwnerId is null).First().Section);

        // Sıralama: puana göre azalan; eşit puanlılar aynı sırayı paylaşır (1, 2, 2, 4...).
        var ordered = rows.OrderByDescending(r => r.Score).ThenBy(r => r.Number).ToList();
        var students = new List<StudentRow>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var r = ordered[i];
            var rank = i > 0 && ordered[i - 1].Score == r.Score ? students[i - 1].Rank : i + 1;
            students.Add(new StudentRow(rank, r.Number ?? "", r.Name ?? "", r.CorrectCount, r.WrongCount, r.BlankCount, r.Net, r.Score, r.PaperId, r.Booklet,
                r.StudentId is { } id ? sections.GetValueOrDefault(id) : null));
        }

        var questions = await db.ExamQuestions.Where(q => q.ExamId == exam.Id).OrderBy(q => q.Booklet).ThenBy(q => q.Number).ToListAsync();
        var answers = await db.StudentAnswers
            .Where(a => a.Paper.ExamId == exam.Id)
            .Select(a => new { a.Paper.Booklet, a.QuestionNumber, a.GivenOption, a.Evaluation })
            .ToListAsync();
        var byQuestion = answers.ToLookup(a => (a.Booklet ?? Booklets.First, a.QuestionNumber));
        var options = Enumerable.Range(0, exam.OptionCount).Select(i => (char)('A' + i)).ToArray();

        var questionStats = questions.Select(q =>
        {
            var qa = byQuestion[(q.Booklet, q.Number)].ToList();
            var counts = options.ToDictionary(o => o, o => qa.Count(a => a.GivenOption == o));
            if (q.IsCancelled) return new QuestionStat(q.Number, q.CorrectOption, q.Points, 0, 0, 0, counts, 0, q.Booklet, true);
            var correct = qa.Count(a => a.Evaluation == AnswerEvaluation.Dogru);
            var blank = qa.Count(a => a.Evaluation == AnswerEvaluation.Bos);
            return new QuestionStat(q.Number, q.CorrectOption, q.Points, correct, qa.Count - correct - blank, blank,
                counts, qa.Count == 0 ? 0 : Math.Round(100.0 * correct / qa.Count, 1), q.Booklet);
        }).ToList();

        var scores = students.Select(s => s.Score).OrderBy(s => s).ToList();
        double avg = 0, median = 0, std = 0;
        if (scores.Count > 0)
        {
            avg = scores.Average();
            median = scores.Count % 2 == 1 ? scores[scores.Count / 2] : (scores[scores.Count / 2 - 1] + scores[scores.Count / 2]) / 2;
            std = Math.Sqrt(scores.Sum(s => (s - avg) * (s - avg)) / scores.Count);
        }

        var pending = await db.StudentExamPapers.CountAsync(p => p.ExamId == exam.Id && p.Status == PaperStatus.KontrolGerekli);

        return new ExamReport(exam, students, questionStats,
            Math.Round(avg, 2), Math.Round(median, 2),
            scores.Count > 0 ? scores[^1] : 0, scores.Count > 0 ? scores[0] : 0,
            Math.Round(std, 2), pending) { Topics = await topics.BuildReportAsync(exam), Shared = SharedStats(exam, questionStats) };
    }

    /// <summary>Soru sırası biliniyorsa aynı sorunun kitapçıklardaki sonuçları toplanır.</summary>
    private static IReadOnlyList<SharedQuestionStat> SharedStats(Exam exam, List<QuestionStat> questions)
    {
        var order = BookletOrder.Of(exam);
        if (exam.BookletCount < 2 || !order.IsComplete) return [];
        return questions.GroupBy(q => order.ToFirst(q.Booklet, q.Number) ?? 0).Where(g => g.Key > 0).OrderBy(g => g.Key).Select(g =>
        {
            int correct = g.Sum(q => q.CorrectCount), wrong = g.Sum(q => q.WrongCount), blank = g.Sum(q => q.BlankCount), all = correct + wrong + blank;
            return new SharedQuestionStat(g.Key, string.Join(", ", g.Where(q => q.Booklet != Booklets.First).OrderBy(q => q.Booklet).Select(q => $"{q.Booklet} {q.Number}")),
                correct, wrong, blank, all == 0 ? 0 : Math.Round(100.0 * correct / all, 1), g.All(q => q.IsCancelled));
        }).ToList();
    }

    public byte[] ToExcel(ExamReport report)
    {
        using var wb = new XLWorkbook();
        var exam = report.Exam;

        // --- Özet
        var summary = wb.Worksheets.Add("Özet");
        var info = new (string, object)[]
        {
            ("Ders", $"{exam.Course.Code} - {exam.Course.Name} ({exam.Course.Term})"),
            ("Sınav", exam.Title),
            ("Sınav Türü", exam.ExamType.GetDisplayName()),
            ("Tarih", exam.ExamDate.ToString("dd.MM.yyyy")),
            ("Puanlama", exam.ScoringMethod.GetDisplayName()),
            ("Soru Sayısı", exam.QuestionCount ?? 0),
            ("Durum", report.IsFinal ? "Kesinleşti" : "KESİNLEŞMEMİŞ (ön izleme)"),
            ("Öğrenci Sayısı", report.Students.Count),
            ("Ortalama", report.Average),
            ("Medyan", report.Median),
            ("En Yüksek", report.Max),
            ("En Düşük", report.Min),
            ("Standart Sapma", report.StdDev)
        }.ToList();
        if (report.HasBooklets) info.Add(("Kitapçık Türleri", string.Join(", ", Booklets.Letters(exam.BookletCount))));
        if (report.CancelledText.Length > 0) info.Add(("İptal Edilen Sorular", $"{report.CancelledText} ({exam.CancelRule.GetDisplayName()})"));
        for (var i = 0; i < info.Count; i++)
        {
            summary.Cell(i + 1, 1).Value = info[i].Item1;
            summary.Cell(i + 1, 1).Style.Font.Bold = true;
            summary.Cell(i + 1, 2).Value = XLCellValue.FromObject(info[i].Item2);
        }
        summary.Columns().AdjustToContents();

        // --- Öğrenci sonuçları
        var ws = wb.Worksheets.Add("Öğrenci Sonuçları");
        string[] headers = ["Sıra", "Öğrenci No", "Ad Soyad", "Doğru", "Yanlış", "Boş", "Net", "Puan"];
        // Sona eklenir: kitapçığı ve şubesi olmayan sınavın sütun düzeni değişmez.
        if (report.HasBooklets) headers = [.. headers, "Kitapçık"];
        if (report.HasSections) headers = [.. headers, "Şube"];
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        var row = 2;
        foreach (var s in report.Students)
        {
            ws.Cell(row, 1).Value = s.Rank;
            ws.Cell(row, 2).Value = s.StudentNumber;
            ws.Cell(row, 3).Value = s.StudentName;
            ws.Cell(row, 4).Value = s.Correct;
            ws.Cell(row, 5).Value = s.Wrong;
            ws.Cell(row, 6).Value = s.Blank;
            ws.Cell(row, 7).Value = s.Net;
            ws.Cell(row, 8).Value = s.Score;
            if (report.HasBooklets) ws.Cell(row, 9).Value = s.Booklet?.ToString() ?? "";
            if (report.HasSections) ws.Cell(row, headers.Length).Value = s.Section ?? "";
            row++;
        }
        if (report.Students.Count > 0)
            ws.Range(1, 1, row - 1, headers.Length).CreateTable("Sonuclar");
        ws.Columns().AdjustToContents();

        // --- Soru analizi
        var qs = wb.Worksheets.Add("Soru Analizi");
        var options = Enumerable.Range(0, exam.OptionCount).Select(i => (char)('A' + i)).ToArray();
        var qHeaders = new List<string> { "Soru", "Doğru Cevap", "Puan", "Doğru", "Yanlış", "Boş", "Başarı %" };
        qHeaders.AddRange(options.Select(o => $"{o} işaretleyen"));
        var anyCancelled = report.Questions.Any(q => q.IsCancelled);
        int bookletColumn = qHeaders.Count + 1, stateColumn = bookletColumn + (report.HasBooklets ? 1 : 0);
        if (report.HasBooklets) qHeaders.Add("Kitapçık");
        if (anyCancelled) qHeaders.Add("Durum");
        for (var c = 0; c < qHeaders.Count; c++) qs.Cell(1, c + 1).Value = qHeaders[c];
        row = 2;
        foreach (var q in report.Questions)
        {
            qs.Cell(row, 1).Value = q.Number;
            qs.Cell(row, 2).Value = q.CorrectOption.ToString();
            qs.Cell(row, 3).Value = q.Points;
            if (!q.IsCancelled)
            {
                qs.Cell(row, 4).Value = q.CorrectCount;
                qs.Cell(row, 5).Value = q.WrongCount;
                qs.Cell(row, 6).Value = q.BlankCount;
                qs.Cell(row, 7).Value = q.SuccessRate;
            }
            for (var o = 0; o < options.Length; o++) qs.Cell(row, 8 + o).Value = q.OptionCounts[options[o]];
            if (report.HasBooklets) qs.Cell(row, bookletColumn).Value = q.Booklet.ToString();
            if (anyCancelled) qs.Cell(row, stateColumn).Value = q.IsCancelled ? "İptal edildi" : "";
            row++;
        }
        if (report.Questions.Count > 0)
            qs.Range(1, 1, row - 1, qHeaders.Count).CreateTable("SoruAnalizi");
        qs.Columns().AdjustToContents();

        if (report.Shared.Count > 0) AddSharedSheet(wb, report.Shared);
        if (report.Topics.HasTopics) AddTopicSheets(wb, report.Topics);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>"Ortak Soru Analizi": bütün kitapçıklar birlikte, A kitapçığının soru sırasıyla.</summary>
    private static void AddSharedSheet(XLWorkbook wb, IReadOnlyList<SharedQuestionStat> questions)
    {
        var ws = wb.Worksheets.Add("Ortak Soru Analizi");
        string[] headers = ["Soru (A)", "Diğer Kitapçıklarda", "Doğru", "Yanlış", "Boş", "Başarı %"];
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        for (var i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            ws.Cell(i + 2, 1).Value = q.Number;
            ws.Cell(i + 2, 2).Value = q.Places;
            if (q.IsCancelled) { ws.Cell(i + 2, 3).Value = "İptal edildi"; continue; }
            ws.Cell(i + 2, 3).Value = q.CorrectCount;
            ws.Cell(i + 2, 4).Value = q.WrongCount;
            ws.Cell(i + 2, 5).Value = q.BlankCount;
            ws.Cell(i + 2, 6).Value = q.SuccessRate;
        }
        ws.Range(1, 1, questions.Count + 1, headers.Length).CreateTable("OrtakSoruAnalizi");
        ws.Columns().AdjustToContents();
    }

    /// <summary>"Konu Analizi" (sınıf) ve "Öğrenci Konu Analizi" (öğrenci × konu, başarı yüzdesi) sayfaları.</summary>
    private static void AddTopicSheets(XLWorkbook wb, TopicReport topics)
    {
        var ws = wb.Worksheets.Add("Konu Analizi");
        string[] headers = ["Konu", "Sorular", "Soru Sayısı", "Doğru", "Yanlış", "Boş", "Sınıf Başarısı %", "Düzey", "İyi Öğrenci", "Çalışması Gereken Öğrenci"];
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        for (var i = 0; i < topics.Topics.Count; i++)
        {
            var t = topics.Topics[i];
            ws.Cell(i + 2, 1).Value = t.Name;
            ws.Cell(i + 2, 2).Value = TopicService.FormatQuestions(t.Questions);
            ws.Cell(i + 2, 3).Value = t.Questions.Count;
            ws.Cell(i + 2, 4).Value = t.Class.Correct;
            ws.Cell(i + 2, 5).Value = t.Class.Wrong;
            ws.Cell(i + 2, 6).Value = t.Class.Blank;
            ws.Cell(i + 2, 7).Value = t.Class.Rate;
            ws.Cell(i + 2, 8).Value = t.Class.Questions == 0 ? "" : t.Class.Level.GetDisplayName();
            ws.Cell(i + 2, 9).Value = t.GoodStudents;
            ws.Cell(i + 2, 10).Value = t.WeakStudents;
        }
        ws.Range(1, 1, topics.Topics.Count + 1, headers.Length).CreateTable("KonuAnalizi");
        ws.Columns().AdjustToContents();

        var st = wb.Worksheets.Add("Öğrenci Konu Analizi");
        st.Cell(1, 1).Value = "Öğrenci No";
        st.Cell(1, 2).Value = "Ad Soyad";
        for (var c = 0; c < topics.Topics.Count; c++) st.Cell(1, c + 3).Value = $"{topics.Topics[c].Name} %";
        for (var r = 0; r < topics.Students.Count; r++)
        {
            var s = topics.Students[r];
            st.Cell(r + 2, 1).Value = s.StudentNumber;
            st.Cell(r + 2, 2).Value = s.StudentName;
            for (var c = 0; c < topics.Topics.Count; c++)
                if (s.Topics.TryGetValue(topics.Topics[c].Id, out var score)) st.Cell(r + 2, c + 3).Value = score.Rate;
        }
        st.Row(1).Style.Font.Bold = true;
        st.SheetView.FreezeRows(1);
        st.Columns().AdjustToContents();
    }
}

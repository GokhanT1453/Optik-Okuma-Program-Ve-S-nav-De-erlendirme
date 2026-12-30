using System.Net;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.DAL;
using OptikSinav.BLL;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>Kitapçık türlü sınav, okutma sonrası anahtar düzeltme ve soru iptali: panelden ve telefon API'sinden uçtan uca.</summary>
public class KeyCorrectionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string KeyA = "ABCDEABCDE";
    private const string KeyB = "CABEDBAEDC";              // aynı sorular, başka sırada
    private const string OrderB = "3 1 2 5 4 7 6 10 9 8";  // B'nin 1. sorusu A'nın 3. sorusudur …

    private HttpClient? _http;

    private async Task<HttpClient> TeacherAsync()
    {
        if (_http is not null) return _http;
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var response = await PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = "ogretmen", ["Password"] = factory.PasswordOf("ogretmen") });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return _http = http;
    }

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private Task<T> DbAsync<T>(Func<ApplicationDbContext, Task<T>> query) => UseAsync(sp => query(sp.GetRequiredService<ApplicationDbContext>()));

    private Task<int> CreateExamAsync(string code, int booklets) => DbAsync(async db =>
    {
        var course = new Course { Code = code, Name = "Deneme", Term = "2026-2027 Güz", InstitutionId = db.DemoInstitutionId() };
        foreach (var user in await db.Users.ToListAsync()) course.Assignments.Add(new CourseAssignment { UserId = user.Id });
        var exam = new Exam { Course = course, CreatedById = db.TeacherId(), Title = code, ExamDate = DateTime.Today, Status = ExamStatus.AnahtarBekleniyor, BookletCount = booklets };
        db.Exams.Add(exam);
        await db.SaveChangesAsync();
        return exam.Id;
    });

    private Task<OperationResult> ProcessAsync(int examId, Func<ExamProcessingService, Exam, Task<OperationResult>> action) => UseAsync(async sp =>
        await action(sp.GetRequiredService<ExamProcessingService>(),
            await sp.GetRequiredService<ApplicationDbContext>().Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId)));

    private Task<OperationResult> PaperAsync(int examId, string number, string name, string answers, char? booklet) =>
        ProcessAsync(examId, (p, e) => p.ScanPaperAsync(e, number, name, answers, ScanSource.ManuelGiris, null, null, booklet: booklet));

    private Task<Dictionary<string, double>> ScoresAsync(int examId) => DbAsync(db =>
        db.ExamResults.Where(r => r.ExamId == examId).Select(r => new { Number = r.Paper.ReadStudentNumber!, r.Score }).ToDictionaryAsync(r => r.Number, r => r.Score));

    private static Dictionary<string, string> KeyFields(IEnumerable<(char Booklet, string Key)> keys, CancelRule rule, params string[] cancelled)
    {
        var fields = new Dictionary<string, string> { ["rule"] = rule.ToString() };
        foreach (var (booklet, key) in keys)
            for (var i = 0; i < key.Length; i++) fields[$"key_{booklet}_{i + 1}"] = key[i].ToString();
        foreach (var c in cancelled) fields[$"cancel_{c}"] = "1";
        return fields;
    }

    /// <summary>İşlem sonucu bir sonraki sayfada gösterilir.</summary>
    private static async Task<string> ResultAsync(HttpClient http, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await PageAsync(http, response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Booklet_exam_is_scored_corrected_and_reported()
    {
        var examId = await CreateExamAsync("KITAP1", 2);
        var http = await TeacherAsync();

        // 1) İki anahtar da okutulmadan onaylanamaz
        var page = await PageAsync(http, $"/Exams/Details/{examId}");
        Assert.Contains("A Anahtarını Okut", page);
        Assert.Contains("B Anahtarını Okut", page);
        await PostAsync(http, $"/Exams/ScanKey/{examId}", "/Exams/ScanKey", new() { ["ExamId"] = $"{examId}", ["Booklet"] = "A", ["Answers"] = KeyA });
        Assert.False((await ProcessAsync(examId, (p, e) => p.ApproveAnswerKeyAsync(e, null))).Succeeded);
        Assert.Contains("<option value=\"B\" selected", await PageAsync(http, $"/Exams/ScanKey/{examId}")); // sıradaki eksik tür seçili gelir
        await PostAsync(http, $"/Exams/ScanKey/{examId}", "/Exams/ScanKey", new() { ["ExamId"] = $"{examId}", ["Booklet"] = "B", ["Answers"] = KeyB });
        var approved = await ProcessAsync(examId, (p, e) => p.ApproveAnswerKeyAsync(e, null));
        Assert.True(approved.Succeeded, approved.Message);

        // 2) Her öğrenci kendi kitapçığının anahtarıyla puanlanır
        await PaperAsync(examId, "1001", "Ali Ak", KeyA, 'A');
        await PaperAsync(examId, "1002", "Banu Boz", KeyB, 'B');
        await PaperAsync(examId, "1003", "Can Cam", "ABCDAABCDE", 'A');   // A'nın 5. sorusu yanlış
        await PaperAsync(examId, "1004", "Derya Dal", "CABADBAEDC", 'B'); // B'nin 4. sorusu = A'nın 5. sorusu yanlış
        var unknown = await PaperAsync(examId, "1005", "Ece Er", KeyB, null);
        Assert.Equal(ResultKind.Warning, unknown.Kind);
        Assert.Contains("Kitapçık türü", unknown.Message);
        Assert.Equal([100, 100, 90, 90], (await ScoresAsync(examId)).OrderBy(s => s.Key).Select(s => s.Value));

        // 3) Kontrol kuyruğunda kitapçık seçilince kâğıt puanlanır
        var paperId = unknown.EntityId;
        Assert.Contains("booklet-select is-invalid", await PageAsync(http, $"/Exams/EditPaper/{examId}?paperId={paperId}"));
        await PostAsync(http, $"/Exams/EditPaper/{examId}?paperId={paperId}", $"/Exams/EditPaper/{examId}", new()
        {
            ["ExamId"] = $"{examId}", ["PaperId"] = $"{paperId}", ["StudentNumber"] = "1005", ["StudentName"] = "Ece Er", ["Answers"] = KeyB, ["Booklet"] = "B"
        });
        Assert.Equal(100, (await ScoresAsync(examId))["1005"]);

        // 4) Soru sırası girilmeden ortak soru analizi yoktur; hatalı sıra kaydedilmez, yazılan kaybolmaz
        Assert.DoesNotContain("Bütün kitapçıklar birlikte", await PageAsync(http, $"/Reports/Exam/{examId}"));
        var wrong = await PostAsync(http, $"/Exams/BookletOrder/{examId}", $"/Exams/BookletOrder/{examId}", new() { ["order_B"] = "3 3 2 5 4 7 6 10 9 8" });
        Assert.Contains("3 3 2 5 4", WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync()));
        Assert.Contains("Soru sırası kaydedildi", await ResultAsync(http,
            await PostAsync(http, $"/Exams/BookletOrder/{examId}", $"/Exams/BookletOrder/{examId}", new() { ["order_B"] = OrderB })));

        // 5) A'nın 5. sorusu iptal edilince B'deki karşılığı (4. soru) da iptal olur ve herkes yeniden puanlanır
        Assert.Contains("yeniden puanlanır", await PageAsync(http, $"/Exams/CorrectKey/{examId}"));
        var message = await ResultAsync(http, await PostAsync(http, $"/Exams/CorrectKey/{examId}", $"/Exams/CorrectKey/{examId}",
            KeyFields([('A', KeyA), ('B', KeyB)], CancelRule.PuaniDagit, "A_5")));
        Assert.Contains("5 kâğıt yeniden puanlandı", message);
        Assert.Contains("2 öğrencinin puanı değişti", message);
        Assert.All((await ScoresAsync(examId)).Values, s => Assert.Equal(100, s));
        Assert.Equal(["A5", "B4"], await DbAsync(db => db.ExamQuestions.Where(q => q.ExamId == examId && q.IsCancelled)
            .OrderBy(q => q.Booklet).Select(q => $"{q.Booklet}{q.Number}").ToListAsync()));

        // 6) Rapor, karne ve Excel
        var report = await PageAsync(http, $"/Reports/Exam/{examId}");
        Assert.Contains("Bütün kitapçıklar birlikte", report);
        Assert.Contains("İptal edilen:</strong> A 5, B 4", report);
        Assert.Contains("B kitapçığı", report);
        var derya = await DbAsync(db => db.StudentExamPapers.Where(p => p.ExamId == examId && p.ReadStudentNumber == "1004").Select(p => p.Id).SingleAsync());
        var card = await PageAsync(http, $"/Reports/Student/{examId}?paperId={derya}");
        Assert.Contains("B kitapçığı", card);
        Assert.Contains("4. soru: iptal edildi", card);
        var excel = await UseAsync(async sp =>
        {
            var exam = await sp.GetRequiredService<ApplicationDbContext>().Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId);
            var reports = sp.GetRequiredService<ReportService>();
            var built = await reports.BuildAsync(exam);
            Assert.Equal(10, built.Shared.Count);
            Assert.All(built.Shared.Where(q => q.Number != 5), q => Assert.Equal((5, 0, 0), (q.CorrectCount, q.WrongCount, q.BlankCount)));
            Assert.True(built.Shared[4].IsCancelled);
            Assert.DoesNotContain(built.Hardest(20), h => h.Name.StartsWith("5. soru"));
            return new XLWorkbook(new MemoryStream(reports.ToExcel(built)));
        });
        using (excel)
        {
            Assert.Equal("Kitapçık", excel.Worksheet(2).Cell(1, 9).GetString());
            Assert.Equal("İptal edildi", excel.Worksheet("Ortak Soru Analizi").Cell(6, 3).GetString());
        }

        // 7) Aynı değişiklik ikinci kez kaydedilirse puanlara dokunulmaz; iptal geri alınabilir
        Assert.Contains("değişiklik yok", await ResultAsync(http, await PostAsync(http, $"/Exams/CorrectKey/{examId}", $"/Exams/CorrectKey/{examId}",
            KeyFields([('A', KeyA), ('B', KeyB)], CancelRule.PuaniDagit, "A_5"))));
        await PostAsync(http, $"/Exams/CorrectKey/{examId}", $"/Exams/CorrectKey/{examId}", KeyFields([('A', KeyA), ('B', KeyB)], CancelRule.PuaniDagit));
        Assert.Equal([100, 100, 90, 90, 100], (await ScoresAsync(examId)).OrderBy(s => s.Key).Select(s => s.Value));

        // 8) Kesinleşen sınavda düzeltme yapılamaz
        await DbAsync(db => db.Exams.Where(e => e.Id == examId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExamStatus.Kesinlesti)));
        Assert.Equal(HttpStatusCode.Redirect, (await http.GetAsync($"/Exams/CorrectKey/{examId}")).StatusCode);
        Assert.False((await ProcessAsync(examId, async (p, e) =>
        {
            try { return await p.CorrectKeyAsync(e, new Dictionary<char, KeyCorrection>(), CancelRule.HerkeseDogru, null); }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { return OperationResult.Fail(ex.Message); }
        })).Succeeded);
    }

    [Fact]
    public async Task Corrected_option_rescores_papers_and_frees_the_queue()
    {
        var examId = await CreateExamAsync("DUZELT1", 1);
        await ProcessAsync(examId, (p, e) => p.ScanAnswerKeyAsync(e, KeyA, ScanSource.ManuelGiris, null, null));
        await ProcessAsync(examId, (p, e) => p.ApproveAnswerKeyAsync(e, null));
        await PaperAsync(examId, "2001", "Ali Ak", KeyA, null);
        await PaperAsync(examId, "2002", "Banu Boz", "DBCDEABCDE", null);                                             // 1. soru: D
        Assert.Equal(ResultKind.Warning, (await PaperAsync(examId, "2003", "Can Cam", "ABCDEABCD?", null)).Kind); // 10. soru belirsiz

        var http = await TeacherAsync();
        var page = await PageAsync(http, $"/Exams/CorrectKey/{examId}");
        Assert.DoesNotContain("kitapçı", page[page.IndexOf("correctForm")..]); // tek türlü sınavda kitapçıktan söz edilmez

        // 1. sorunun doğru şıkkı D olmalıymış; 10. soru iptal, herkese doğru
        var message = await ResultAsync(http, await PostAsync(http, $"/Exams/CorrectKey/{examId}", $"/Exams/CorrectKey/{examId}",
            KeyFields([('A', "DBCDEABCDE")], CancelRule.HerkeseDogru, "A_10")));
        Assert.Contains("Kontrol kuyruğundaki 1 kâğıt da puanlandı", message);
        var scores = await ScoresAsync(examId);
        Assert.Equal((90d, 100d, 90d), (scores["2001"], scores["2002"], scores["2003"]));

        // Eski anahtar sürümü durur, yenisi onaylıdır; işlem kaydında ne değiştiği yazar
        var keys = await DbAsync(db => db.AnswerKeys.Where(k => k.ExamId == examId).OrderBy(k => k.Version).ToListAsync());
        Assert.Equal([(KeyA, false), ("DBCDEABCDE", true)], keys.Select(k => (k.Answers, k.IsApproved)));
        Assert.Contains("1. soru A → D", await DbAsync(db => db.AuditLogs.Where(a => a.Action == "CevapAnahtariDuzeltildi").OrderBy(a => a.Id).Select(a => a.Details).LastAsync()));

        // Sonradan okutulan kâğıt da yeni anahtara göre puanlanır
        await PaperAsync(examId, "2004", "Derya Dal", "DBCDEABCD-", null);
        Assert.Equal(100, (await ScoresAsync(examId))["2004"]);

        // Bütün sorular iptal edilemez, eksik şık kabul edilmez: hiçbir şey değişmez
        var all = await ResultAsync(http, await PostAsync(http, $"/Exams/CorrectKey/{examId}", $"/Exams/CorrectKey/{examId}",
            KeyFields([('A', "DBCDEABCDE")], CancelRule.HerkeseDogru, [.. Enumerable.Range(1, 10).Select(i => $"A_{i}")])));
        Assert.Contains("tamamı iptal edilemez", all);
        await PostAsync(http, $"/Exams/CorrectKey/{examId}", $"/Exams/CorrectKey/{examId}", KeyFields([('A', "DBCDEABCD")], CancelRule.HerkeseDogru));
        Assert.Equal(1, await DbAsync(db => db.ExamQuestions.CountAsync(q => q.ExamId == examId && q.IsCancelled)));
        Assert.Equal(100, (await ScoresAsync(examId))["2002"]);
    }

    [Fact]
    public async Task Topics_and_similarity_follow_the_booklet()
    {
        var examId = await CreateExamAsync("KITAP2", 2);
        await ProcessAsync(examId, (p, e) => p.ScanAnswerKeyAsync(e, KeyA, ScanSource.ManuelGiris, null, null, booklet: 'A'));
        await ProcessAsync(examId, (p, e) => p.ScanAnswerKeyAsync(e, KeyB, ScanSource.ManuelGiris, null, null, booklet: 'B'));
        Assert.True((await ProcessAsync(examId, (p, e) => p.ApproveAnswerKeyAsync(e, null))).Succeeded);
        await PaperAsync(examId, "3001", "Ali Ak", "ABCDAABCDE", 'A');    // A5 yanlış
        await PaperAsync(examId, "3002", "Banu Boz", "CABADBAEDC", 'B');  // B4 = A5 yanlış
        await PaperAsync(examId, "3003", "Can Cam", "ABCDAABCDE", 'A');

        // A'nın 1-5. soruları bir konu, 6-10. soruları başka konu
        await DbAsync(async db =>
        {
            var courseId = await db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync();
            CourseTopic[] topics = [new() { CourseId = courseId, Name = "Limit", SortOrder = 1 }, new() { CourseId = courseId, Name = "Türev", SortOrder = 2 }];
            db.CourseTopics.AddRange(topics);
            await db.SaveChangesAsync();
            db.ExamQuestionTopics.AddRange(Enumerable.Range(1, 10).Select(q => new ExamQuestionTopic { ExamId = examId, QuestionNumber = q, TopicId = topics[q <= 5 ? 0 : 1].Id }));
            return await db.SaveChangesAsync();
        });

        Task<(ExamReport Report, SimilarityReport Similar)> BuildAsync() => UseAsync(async sp =>
        {
            var exam = await sp.GetRequiredService<ApplicationDbContext>().Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId);
            return (await sp.GetRequiredService<ReportService>().BuildAsync(exam), await sp.GetRequiredService<SimilarityService>().BuildAsync(exam));
        });

        var (before, similar) = await BuildAsync();
        Assert.Equal(1, before.Topics.UnmappedPapers); // B'nin sırası bilinmiyor: Banu konu analizine girmez
        Assert.DoesNotContain(before.Topics.Students, s => s.StudentNumber == "3002" && s.Topics.Count > 0);
        var pair = Assert.Single(similar.Pairs);       // yalnızca aynı kitapçıktaki iki öğrenci karşılaştırılır
        Assert.Equal(["Ali Ak", "Can Cam"], new[] { pair.PaperA, pair.PaperB }.Select(id => similar.Papers[id].StudentName).Order());
        Assert.True(similar.SmallClass);

        await ProcessAsync(examId, (p, e) => p.SaveBookletOrderAsync(e, new Dictionary<char, string?> { ['B'] = OrderB }));
        var (after, _) = await BuildAsync();
        Assert.Equal(0, after.Topics.UnmappedPapers);
        var banu = after.Topics.Students.Single(s => s.StudentNumber == "3002");
        Assert.Equal([80, 100], after.Topics.Topics.Select(t => banu.Topics[t.Id].Rate));

        var http = await TeacherAsync();
        var paper = await DbAsync(db => db.StudentExamPapers.Where(p => p.ExamId == examId && p.ReadStudentNumber == "3002").Select(p => p.Id).SingleAsync());
        // Limit konusu B kitapçığında 1-5. sorulara denk gelir (3 1 2 5 4); karnede öğrencinin kendi numaraları yazar
        Assert.Matches("(?s)Limit</td>\\s*<td class=\"small text-muted\">1-5", await PageAsync(http, $"/Reports/Student/{examId}?paperId={paper}"));
        Assert.Contains("aynı kitapçığı", await PageAsync(http, $"/Reports/Similarity/{examId}"));
        Assert.Contains("A kitapçığının", await PageAsync(http, $"/Topics/Exam/{examId}"));
    }

    [Fact]
    public async Task Booklet_count_is_chosen_on_the_exam_form_and_printed_on_the_sheet()
    {
        var http = await TeacherAsync();
        var courseId = await DbAsync(db => db.Courses.Where(c => c.Code == "BIL101").Select(c => c.Id).SingleAsync());
        Dictionary<string, string> Fields(string booklets, string sheet = "OptikForm", string sequence = "7") => new()
        {
            ["CourseId"] = $"{courseId}", ["ExamType"] = "AraSinav", ["Sequence"] = sequence,
            ["TitleNote"] = "", ["ExamDate"] = "2026-12-22", ["OptionCount"] = "5", ["TotalPoints"] = "100", ["ScoringMethod"] = "YanlisGoturmez", ["SheetType"] = sheet, ["BookletCount"] = booklets
        };
        async Task<int> CreateAsync(Dictionary<string, string> fields)
        {
            var response = await PostAsync(http, "/Exams/Create", "/Exams/Create", fields);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return int.Parse(response.Headers.Location!.ToString().Split('/')[^1]);
        }
        Task<int> CountAsync(int id) => DbAsync(db => db.Exams.Where(e => e.Id == id).Select(e => e.BookletCount).SingleAsync());

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/Exams/Create", "/Exams/Create", Fields("5"))).StatusCode); // en çok 4 tür
        var examId = await CreateAsync(Fields("3"));
        Assert.Equal(3, await CountAsync(examId));
        Assert.Contains("value=\"3\" selected", (await PageAsync(http, $"/Exams/Edit/{examId}")).Replace("selected=\"selected\" value=\"3\"", "value=\"3\" selected"));
        await PostAsync(http, $"/Exams/Edit/{examId}", $"/Exams/Edit/{examId}", Fields("2"));
        Assert.Equal(2, await CountAsync(examId));

        var pdf = await http.GetAsync(Regex.Match(await PageAsync(http, $"/Exams/Details/{examId}"), "href=\"(/Exams/Form[^\"]*)\"").Groups[1].Value);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);

        // Serbest sınav kâğıdında kitapçık türü yoktur
        Assert.Equal(1, await CountAsync(await CreateAsync(Fields("4", "SerbestKagit", "8"))));
    }

    [Fact]
    public async Task Phone_reads_and_sends_the_booklet()
    {
        var examId = await CreateExamAsync("KITAP3", 2);
        var api = factory.NewClient();
        await api.LoginAsync("ogretmen", factory.PasswordOf("ogretmen"));

        static byte[] Sheet(string answers, char? booklet, string? number = null) =>
            OmrEngineTests.Photo(new FormFill(answers, number, Booklet: booklet), rotateDegrees: 3, bookletCount: 2);

        var detail = await api.GetExamAsync(examId);
        Assert.Equal(["A", "B"], detail.Exam.BookletLetters);

        // Yeni uygulama türü gönderir; türü göndermeyen eski uygulamada sunucu fotoğraftan okur
        Assert.Equal("Success", (await api.SubmitAnswerKeyAsync(examId, KeyA, 1, Sheet(KeyA, 'A'), booklet: "A")).Kind);
        Assert.DoesNotContain(ExamActions.ApproveKey, (await api.GetExamAsync(examId)).AllowedActions);
        Assert.Equal("Success", (await api.SubmitAnswerKeyAsync(examId, KeyB, 1, Sheet(KeyB, 'B'))).Kind);
        detail = await api.GetExamAsync(examId);
        Assert.Equal([new("A", KeyA, false), new("B", KeyB, false)], detail.Keys!);
        Assert.Contains(ExamActions.ApproveKey, detail.AllowedActions);
        Assert.DoesNotContain(ExamActions.BulkScan, detail.AllowedActions);
        Assert.DoesNotContain(ExamActions.CorrectKey, detail.AllowedActions);
        Assert.Equal("Success", (await api.ApproveAnswerKeyAsync(examId)).Kind);

        // Anahtar onaylanınca toplu okutma ve anahtar düzeltme bağlantıları çıkar; düzeltmeyi kontrol görevlisi göremez
        var approved = (await api.GetExamAsync(examId)).AllowedActions;
        Assert.Contains(ExamActions.BulkScan, approved);
        Assert.Contains(ExamActions.CorrectKey, approved);
        var reader = factory.NewClient();
        await reader.LoginAsync("kontrol", factory.PasswordOf("kontrol"));
        var readerActions = (await reader.GetExamAsync(examId)).AllowedActions;
        Assert.Contains(ExamActions.BulkScan, readerActions);
        Assert.DoesNotContain(ExamActions.CorrectKey, readerActions);

        var photo = Sheet(KeyB, 'B', "4001");
        var read = OmrEngine.Read(photo, bookletCount: 2);
        var saved = await api.SubmitPaperAsync(examId, read.StudentNumber, "Ali Ak", read.AnswersFor(10), read.Confidence, photo, booklet: read.Booklet?.ToString());
        Assert.Contains("B kitapçığı", saved.Message);
        Assert.Contains("puan 100", saved.Message);
        Assert.Contains("puan 100", (await api.SubmitPaperAsync(examId, "4002", "Banu Boz", KeyB, 1, Sheet(KeyB, 'B', "4002"))).Message);

        // Tür işaretlenmemişse kâğıt kontrol kuyruğuna düşer
        var missing = await api.SubmitPaperAsync(examId, "4003", "Can Cam", KeyA, 1, Sheet(KeyA, null, "4003"));
        Assert.Equal("Warning", missing.Kind);
        Assert.Contains("Kitapçık türü", missing.Message);
    }
}
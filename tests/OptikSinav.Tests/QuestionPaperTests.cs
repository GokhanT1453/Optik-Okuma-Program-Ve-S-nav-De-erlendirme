using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.Omr.PhotoPaper;
using OptikSinav.DAL;
using OptikSinav.BLL;
using OptikSinav.BLL.Freeform;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>
/// Soru kâğıdını kamerayla kaydetme uçtan uca: question-paper.js ve bulk-scan.js'in gönderdiği istekler aynı sırayla gönderilir.
/// Kâğıt iki sayfadır: Times (1. sayfa, ad soyad satırı var) ve TwoColumns (2. sayfa).
/// </summary>
public class QuestionPaperTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly CameraExam.Style[] Paper = [CameraExam.Times, CameraExam.TwoColumns];
    private static readonly Lazy<int[]> Counts = new(() => [.. Paper.Select(CameraExam.QuestionCount)]);
    private static int Total => Counts.Value.Sum();

    private HttpClient? _http;
    private string _token = "";

    private async Task<HttpClient> TeacherAsync()
    {
        if (_http is not null) return _http;
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = "ogretmen", ["Password"] = factory.PasswordOf("ogretmen") });
        _token = Regex.Match(await http.GetStringAsync("/Exams/Create"), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return _http = http;
    }

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private Task<Exam> ExamAsync(int id) => UseAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Exams.AsNoTracking().FirstAsync(e => e.Id == id));

    private Task<int> CreateExamAsync(string code) => UseAsync(async sp =>
    {
        var db = sp.GetRequiredService<ApplicationDbContext>();
        var course = new Course { Code = code, Name = "Deneme", Term = "2026-2027 Güz", InstitutionId = db.DemoInstitutionId() };
        foreach (var user in await db.Users.ToListAsync()) course.Assignments.Add(new CourseAssignment { UserId = user.Id });
        var exam = new Exam { Course = course, CreatedById = db.TeacherId(), Title = code, ExamDate = DateTime.Today, SheetType = SheetType.SerbestKagit };
        db.Exams.Add(exam);
        foreach (var (number, name) in new[] { ("6001", "Ali Ak"), ("6002", "Banu Boz") })
            if (!await db.Students.AnyAsync(s => s.StudentNumber == number)) db.Students.Add(new Student { StudentNumber = number, FullName = name, InstitutionId = course.InstitutionId });
        await db.SaveChangesAsync();
        return exam.Id;
    });

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(string url, HttpContent content)
    {
        var http = await TeacherAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Add("RequestVerificationToken", _token);
        var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default);
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> FormAsync(string url, params (string Name, object Value)[] fields)
    {
        var form = new MultipartFormDataContent { { new StringContent("1"), "_" } };
        foreach (var (name, value) in fields)
            if (value is byte[] file) form.Add(new ByteArrayContent(file), name, "kagit.jpg");
            else form.Add(new StringContent(value.ToString()!), name);
        return SendAsync(url, form);
    }

    private async Task<JsonElement> OkAsync(Task<(HttpStatusCode Status, JsonElement Body)> request)
    {
        var (status, body) = await request;
        Assert.True(status == HttpStatusCode.OK, $"{status}: {body}");
        return body;
    }

    private async Task<string> ErrorAsync(Task<(HttpStatusCode Status, JsonElement Body)> request)
    {
        var (status, body) = await request;
        Assert.Equal(HttpStatusCode.BadRequest, status);
        return body.GetProperty("error").GetString()!;
    }

    private Task<JsonElement> AddPageAsync(int examId, int page, float rotate = 3) =>
        OkAsync(FormAsync($"/QuestionPaper/AddPage/{examId}", ("photo", Photo(page, null, rotate: rotate))));

    /// <param name="answers">Bütün kâğıdın cevapları; null ise boş kâğıt.</param>
    private static byte[] Photo(int page, string? answers, int hand = 1, float rotate = 3)
    {
        var from = page == 1 ? 0 : Counts.Value[0];
        var (sheet, _) = CameraExam.Draw(Paper[page - 1], answers?.Substring(from, Counts.Value[page - 1]), hand);
        using (sheet) return PhotoSim.Photograph(sheet, rotate, scale: 1.05f);
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> SaveAsync(int examId, JsonElement state, string answers, MapArea? name = null, MapArea? number = null) =>
        SendAsync($"/QuestionPaper/Save/{examId}", JsonContent.Create(new
        {
            questions = state.GetProperty("questions").EnumerateArray().Select((q, i) => new { answer = answers[i] == '-' ? null : answers[i].ToString(), options = q.GetProperty("options") }),
            nameArea = name, numberArea = number
        }));

    private static string? Text(JsonElement row, string name) => row.GetProperty(name).GetString();
    private static int Length(JsonElement state, string name) => state.GetProperty(name).GetArrayLength();
    private static string Answers(int seed) => CameraExam.RandomAnswers(Total, 5, seed);
    private static string Key => Answers(1).Replace('-', 'C');

    [Fact]
    public async Task Paper_is_registered_answered_and_used_for_reading()
    {
        var examId = await CreateExamAsync("KAMERA1");
        var http = await TeacherAsync();
        Assert.Contains($"/QuestionPaper/Index/{examId}", await PageAsync(http, $"/Exams/Details/{examId}"));
        Assert.Contains("Boş kâğıdın her sayfasını bir kez çekin", await PageAsync(http, $"/QuestionPaper/Index/{examId}"));

        // 1. Sayfalar ters sırada eklenir, sonra düzeltilir; aynı sayfa ikinci kez eklenmez
        Assert.Contains($"{Counts.Value[1]} soru bulundu", Text(await AddPageAsync(examId, 2), "message"));
        var state = (await AddPageAsync(examId, 1)).GetProperty("state");
        Assert.Contains("aynı görünüyor", await ErrorAsync(FormAsync($"/QuestionPaper/AddPage/{examId}", ("photo", Photo(1, null, rotate: -2)))));
        state = (await OkAsync(FormAsync($"/QuestionPaper/MovePageUp/{examId}", ("page", 2)))).GetProperty("state");
        Assert.Equal((2, Total), (Length(state, "pages"), Length(state, "questions")));
        Assert.Equal(1, state.GetProperty("questions")[0].GetProperty("options")[0].GetProperty("page").GetInt32());
        Assert.Equal(2, state.GetProperty("questions")[Counts.Value[0]].GetProperty("options")[0].GetProperty("page").GetInt32());

        var image = Text(state.GetProperty("pages")[0], "url")!;
        Assert.Equal("image/jpeg", (await http.GetAsync(image)).Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/QuestionPaper/Image/{examId}?file=..%2F..%2Fsource.pdf")).StatusCode);

        // 2. Dokunulan harf bulunur; boş yerde bulunmaz
        var option = state.GetProperty("questions")[0].GetProperty("options")[2];
        double x = option.GetProperty("x").GetDouble() + 1, y = option.GetProperty("y").GetDouble() + 1;
        async Task<JsonElement> SnapAsync(double px, double py) =>
            JsonDocument.Parse(await http.GetStringAsync(FormattableString.Invariant($"/QuestionPaper/Snap/{examId}?page=1&x={px}&y={py}"))).RootElement.GetProperty("box");
        Assert.Equal(option.GetProperty("x").GetDouble(), (await SnapAsync(x, y)).GetProperty("x").GetDouble(), 0.7);
        Assert.Equal(JsonValueKind.Null, (await SnapAsync(5, 290)).ValueKind);

        // 3. Doğru şıklar: eksik cevapla başlanamaz
        await OkAsync(SaveAsync(examId, state, "-" + Key[1..]));
        Assert.Contains("1 sorunun doğru cevabı seçilmedi: 1", await ErrorAsync(FormAsync($"/QuestionPaper/Start/{examId}")));
        await OkAsync(SaveAsync(examId, state, Key, new MapArea { Page = 1, X = 38, Y = 21, W = 62, H = 10 }));
        Assert.Equal($"/Exams/Details/{examId}", Text(await OkAsync(FormAsync($"/QuestionPaper/Start/{examId}")), "url"));

        var exam = await ExamAsync(examId);
        Assert.Equal((ExamStatus.AnahtarOnaylandi, (int?)Total), (exam.Status, exam.QuestionCount));
        Assert.Equal(Key, await UseAsync(async sp => string.Concat(await sp.GetRequiredService<ApplicationDbContext>().ExamQuestions
            .Where(q => q.ExamId == examId).OrderBy(q => q.Number).Select(q => q.CorrectOption).ToListAsync())));

        // 4. Onaydan sonra kâğıt değiştirilemez ama görülebilir
        Assert.NotEmpty(await ErrorAsync(SaveAsync(examId, state, Key)));
        Assert.NotEmpty(await ErrorAsync(FormAsync($"/QuestionPaper/RemovePage/{examId}", ("page", 1))));
        Assert.DoesNotContain("paperStart", await PageAsync(http, $"/QuestionPaper/Index/{examId}"));
        Assert.Contains("Kendi soru kâğıdınız", await PageAsync(http, $"/Exams/Details/{examId}"));
        Assert.DoesNotContain("QR", Regex.Replace(await PageAsync(http, $"/Exams/ScanPaper/{examId}"), "value=\"[^\"]*\"", "")); // rastgele güvenlik anahtarında geçebilir

        // 5. Toplu okutma: ikinci öğrencinin 2. sayfası eksik, üçüncü kâğıt tamam
        Assert.Contains("data-grouping=\"sequence\"", await PageAsync(http, $"/BulkScan/Index/{examId}"));
        string first = Answers(11), third = Answers(13);
        var (tokens, pages) = (new List<string>(), new List<int>());
        foreach (var photo in new[] { Photo(1, first, 1, -3), Photo(2, first, 1, 2), Photo(1, Answers(12), 2), Photo(1, third, 5, 1), Photo(2, third, 5, -2) })
        {
            var upload = await OkAsync(FormAsync($"/BulkScan/Upload/{examId}", ("file", photo)));
            tokens.Add(Text(upload.GetProperty("pages")[0], "token")!);
            pages.Add((await OkAsync(FormAsync($"/BulkScan/Identify/{examId}", ("token", tokens[^1]), ("likely", 1)))).GetProperty("page").GetInt32());
        }
        Assert.Equal([1, 2, 1, 1, 2], pages);
        var arranged = await OkAsync(FormAsync($"/BulkScan/Arrange/{examId}",
            [.. tokens.Select(t => ("tokens", (object)t)), .. pages.Select(p => ("pages", (object)p)), ("reversed", false)]));
        var papers = arranged.GetProperty("papers").EnumerateArray().ToList();
        Assert.Equal([false, true, false], papers.Select(p => Text(p, "error") is not null));

        var rows = new List<JsonElement>();
        foreach (var paper in papers.Where(p => Text(p, "error") is null))
            rows.Add(await OkAsync(FormAsync($"/BulkScan/Read/{examId}", [.. paper.GetProperty("tokens").EnumerateArray().Select(t => ("tokens", (object)t.GetString()!))])));
        Assert.All(rows, r => Assert.True(r.GetProperty("needsNumber").GetBoolean()));
        Assert.Equal("image/png", (await http.GetAsync(Text(rows[0], "nameImageUrl"))).Content.Headers.ContentType!.MediaType);

        // Numara kayıtlı öğrencinin: ad yazılmadan tamamlanır
        var done = await OkAsync(FormAsync($"/BulkScan/Fix/{examId}", ("paperId", rows[0].GetProperty("paperId").GetInt32()), ("studentNumber", "6001")));
        Assert.Equal(("ok", "Ali Ak"), (Text(done, "status"), Text(done, "studentName")));
        var correct = first.Zip(Key).Count(p => p.First == p.Second);
        Assert.StartsWith($"{correct} D / ", Text(done, "result"));
        Assert.EndsWith($"/ {first.Count(c => c == '-')} B", Text(done, "result"));
        Assert.StartsWith($"{third.Zip(Key).Count(p => p.First == p.Second)} D / ", Text(await OkAsync(
            FormAsync($"/BulkScan/Fix/{examId}", ("paperId", rows[1].GetProperty("paperId").GetInt32()), ("studentNumber", "6002"))), "result"));
    }

    [Fact]
    public async Task Pages_can_be_removed_turned_and_replaced()
    {
        var examId = await CreateExamAsync("KAMERA2");
        await AddPageAsync(examId, 1);
        var state = (await AddPageAsync(examId, 2)).GetProperty("state");
        var files = Path.Combine(factory.TempDir, "templates", $"{examId}");
        await OkAsync(SaveAsync(examId, state, Key, new MapArea { Page = 2, X = 20, Y = 20, W = 40, H = 9 }));

        // 1. sayfa silinince 2. sayfa öne kayar; cevapları ve ad alanı yerinde kalır
        state = (await OkAsync(FormAsync($"/QuestionPaper/RemovePage/{examId}", ("page", 1)))).GetProperty("state");
        Assert.Equal((1, Counts.Value[1]), (Length(state, "pages"), Length(state, "questions")));
        Assert.Equal(Key[Counts.Value[0]..], string.Concat(state.GetProperty("questions").EnumerateArray().Select(q => Text(q, "answer"))));
        Assert.Equal(1, state.GetProperty("nameArea").GetProperty("page").GetInt32());
        Assert.Single(Directory.GetFiles(files, "page-*.jpg"));

        // Döndürülen sayfa yeniden aranır (yan duran yazıda soru bulunmaz); dört çeyrek turda başa döner
        for (var i = 0; i < 4; i++) state = (await OkAsync(FormAsync($"/QuestionPaper/RotatePage/{examId}", ("page", 1)))).GetProperty("state");
        Assert.Equal(Counts.Value[1], Length(state, "questions"));

        // Son sayfa da silinince sınav başa döner ve yeniden kaydedilebilir
        state = (await OkAsync(FormAsync($"/QuestionPaper/RemovePage/{examId}", ("page", 1)))).GetProperty("state");
        Assert.Equal(0, Length(state, "pages"));
        Assert.Null((await ExamAsync(examId)).FreeformMapJson);
        Assert.Empty(Directory.GetFiles(files, "page-*.jpg"));
        Assert.Equal(1, Length((await AddPageAsync(examId, 1)).GetProperty("state"), "pages"));

        // Geçersiz bilgi kaydedilmez
        Assert.Contains("şıkları geçersiz", await ErrorAsync(SendAsync($"/QuestionPaper/Save/{examId}",
            JsonContent.Create(new { questions = new[] { new { answer = "A", options = new[] { new { page = 3, x = 1, y = 1, w = 2, h = 2 }, new { page = 1, x = 1, y = 1, w = 2, h = 2 } } } } }))));
        Assert.Contains("açılamadı", (await ErrorAsync(FormAsync($"/QuestionPaper/AddPage/{examId}", ("photo", "resim degil"u8.ToArray())))).Replace("okunamadı", "açılamadı").Replace("değil", "açılamadı"));

        // Başkasının sınavına erişilemez
        var viewer = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await PostAsync(viewer, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = "ogrenci", ["Password"] = factory.PasswordOf("ogrenci") });
        Assert.Contains("AccessDenied", (await viewer.GetAsync($"/QuestionPaper/Index/{examId}")).Headers.Location!.ToString());
    }

    [Fact]
    public async Task Questions_follow_the_printed_numbers_on_the_paper()
    {
        // İki sütunda sorular soldan sağa numaralı (sol 1 3 5…, sağ 2 4 6…); 2. sayfa önce çekilir
        var first = CameraExam.TwoColumns with { Title = "Matematik Vize Sınavı" };
        var (left, count) = (CameraExam.Draw(first).Options.Where(o => o.Box.X < 100).Max(o => o.Question) + 1, CameraExam.QuestionCount(first));
        first = first with { Numbers = [.. Enumerable.Range(0, count).Select(i => i < left ? 2 * i + 1 : 2 * (i - left) + 2)] };
        Assert.Equal(Enumerable.Range(1, count), first.Numbers!.Order());
        var second = CameraExam.Arial with { Numbers = [.. Enumerable.Range(count + 1, CameraExam.QuestionCount(CameraExam.Arial))] };
        var total = count + second.Numbers!.Length;
        async Task<JsonElement> AddAsync(int id, CameraExam.Style style)
        {
            var (sheet, _) = CameraExam.Draw(style);
            using (sheet) return (await OkAsync(FormAsync($"/QuestionPaper/AddPage/{id}", ("photo", PhotoSim.Photograph(sheet, 2, scale: 1.05f))))).GetProperty("state");
        }
        static IEnumerable<int?> Printed(JsonElement state) => state.GetProperty("questions").EnumerateArray().Select(q => q.GetProperty("printed") is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : (int?)null);
        static double At(JsonElement state, int question, string axis) => state.GetProperty("questions")[question].GetProperty("options")[0].GetProperty(axis).GetDouble();

        var examId = await CreateExamAsync("KAMERA5");
        await AddAsync(examId, second);
        var state = await AddAsync(examId, first);
        Assert.Equal(Enumerable.Range(1, total).Cast<int?>(), Printed(state));
        Assert.True(At(state, 0, "x") < 100 && At(state, 1, "x") > 100 && At(state, 2, "x") < 100);
        Assert.Contains("data-find=", await PageAsync(await TeacherAsync(), $"/QuestionPaper/Index/{examId}"));

        // Bir soru silinip yeniden gösterilince numarası kâğıttan okunur; başka soruda olan numara önerilmez
        double x = At(state, 3, "x"), y = At(state, 3, "y");
        var questions = state.GetProperty("questions").EnumerateArray().Select((q, i) => new { answer = "ABCDE"[i % 5].ToString(), options = q.GetProperty("options"), printed = i + 1 }).ToList();
        async Task<JsonElement> SnapAsync() => JsonDocument.Parse(await (await TeacherAsync()).GetStringAsync(
            FormattableString.Invariant($"/QuestionPaper/Snap/{examId}?page=2&x={x + 1}&y={y + 1}&first=true"))).RootElement;
        Assert.Equal(JsonValueKind.Null, (await SnapAsync()).GetProperty("number").ValueKind);
        await OkAsync(SendAsync($"/QuestionPaper/Save/{examId}", JsonContent.Create(new { questions = questions.Where(q => q.printed != 4) })));
        Assert.Equal(4, (await SnapAsync()).GetProperty("number").GetInt32());

        // Yeniden bul: silinen soru geri gelir, ötekilerin cevapları kalır; öğretmenin gösterdiği başka soru korunur
        var added = new { answer = "B", options = JsonSerializer.SerializeToElement(new[] { new { page = 2, x = 20.0, y = 285.0, w = 3.0, h = 3.0 }, new { page = 2, x = 40.0, y = 285.0, w = 3.0, h = 3.0 } }), printed = 90 };
        await OkAsync(SendAsync($"/QuestionPaper/Save/{examId}", JsonContent.Create(new { questions = questions.Where(q => q.printed != 4).Append(added) })));
        var again = await OkAsync(FormAsync($"/QuestionPaper/FindAgain/{examId}", ("page", 2)));
        Assert.Contains($"{count} soru bulundu. Elle eklenen 1 soru korundu", Text(again, "message"));
        state = again.GetProperty("state");
        Assert.Equal(Enumerable.Range(1, total).Append(90).Cast<int?>(), Printed(state));
        Assert.Equal(string.Concat(Enumerable.Range(0, total).Select(i => i == 3 ? '-' : "ABCDE"[i % 5])) + "B",
            string.Concat(state.GetProperty("questions").EnumerateArray().Select(q => Text(q, "answer") ?? "-")));

        // Onaylanan anahtar kâğıttaki numaraların sırasıyladır
        await OkAsync(SendAsync($"/QuestionPaper/Save/{examId}", JsonContent.Create(new { questions })));
        await OkAsync(FormAsync($"/QuestionPaper/Start/{examId}"));
        Assert.Equal(string.Concat(questions.Select(q => q.answer)), await UseAsync(async sp => (await sp.GetRequiredService<ExamProcessingService>().LatestKeyAsync(examId))!.Answers));
        Assert.NotEmpty(await ErrorAsync(FormAsync($"/QuestionPaper/FindAgain/{examId}", ("page", 2))));
    }

    [Fact]
    public async Task Changed_answers_do_not_leave_an_old_key_behind()
    {
        var examId = await CreateExamAsync("KAMERA3");
        await AddPageAsync(examId, 1);
        var state = (await AddPageAsync(examId, 2)).GetProperty("state");

        await UseAsync(async sp =>
        {
            var (db, processing, papers) = (sp.GetRequiredService<ApplicationDbContext>(), sp.GetRequiredService<ExamProcessingService>(), sp.GetRequiredService<QuestionPaperService>());
            var exam = await db.Exams.FirstAsync(e => e.Id == examId);
            Assert.True((await processing.CompleteDefinitionAsync(exam)).Succeeded);

            // Anahtar kâğıttan okutulur: cevaplar soru kâğıdı ekranına da geçer
            var read = await sp.GetRequiredService<FreeformService>().ReadAsync(exam, [Photo(2, Key), Photo(1, Key)], isAnswerKey: true);
            Assert.Equal(Key, read.Answers);
            Assert.True((await processing.ScanAnswerKeyAsync(exam, read.Answers, ScanSource.WebGoruntu, null, null)).Succeeded);
            Assert.Equal(Key, string.Concat(FreeformService.MapOf(exam)!.Questions.Select(q => q.Answer)));

            // Ekranda bir cevap değişince eski anahtar onaylanamaz; ekrandan başlatınca yenisi onaylanır
            var map = FreeformService.MapOf(exam)!;
            var questions = map.Questions.Select(q => new EditedQuestion(q.Answer?.ToString(), [.. q.Options.Select(o => new MapArea { Page = o.Page, X = o.X, Y = o.Y, W = o.W, H = o.H })])).ToList();
            var changed = Key[0] == 'A' ? 'B' : 'A';
            questions[0] = questions[0] with { Answer = changed.ToString() };
            Assert.True((await papers.SaveAsync(exam, new PaperEdit(questions, null, null))).Succeeded);
            Assert.False((await processing.ApproveAnswerKeyAsync(exam, null)).Succeeded);
            Assert.True((await papers.StartAsync(exam, null)).Succeeded);
            Assert.Equal(changed + Key[1..], (await processing.LatestKeyAsync(examId))!.Answers);

            // Başka sınavın kâğıdı okunmaz, nedeni söylenir
            var (sheet, _) = CameraExam.Draw(CameraExam.Arial, "ABCDE");
            using (sheet)
                Assert.Contains("eşleşmedi", (await Assert.ThrowsAsync<OmrException>(() => sp.GetRequiredService<FreeformService>().ReadAsync(exam, [PhotoSim.Photograph(sheet, 2)], isAnswerKey: false))).Message);

            // Seçenek sayısı azalırsa fazla şıklar ve onlara verilmiş cevaplar düşer
            exam.OptionCount = 4;
            QuestionPaperService.TrimOptions(exam);
            map = FreeformService.MapOf(exam)!;
            Assert.All(map.Questions, q => Assert.Equal(4, q.Options.Count));
            Assert.DoesNotContain(map.Questions, q => q.Answer == 'E');
            return true;
        });
    }

    [Fact]
    public async Task Phone_app_reads_the_registered_paper()
    {
        var examId = await CreateExamAsync("KAMERA4");
        await AddPageAsync(examId, 1);
        var state = (await AddPageAsync(examId, 2)).GetProperty("state");
        await OkAsync(SaveAsync(examId, state, Key));

        var api = factory.NewClient();
        await api.LoginAsync("ogretmen", factory.PasswordOf("ogretmen"));
        var detail = await api.GetExamAsync(examId);
        Assert.True(detail.Exam is { HasNoCode: true, PageCount: 2 });
        Assert.Contains(ExamActions.QuestionPaper, detail.AllowedActions);
        Assert.DoesNotContain(ExamActions.ScanBlank, detail.AllowedActions);
        Assert.Empty(detail.Camera!.Marks);

        await OkAsync(FormAsync($"/QuestionPaper/Start/{examId}"));
        Assert.Contains(ExamActions.ScanPaper, (await api.GetExamAsync(examId)).AllowedActions);

        var answers = Answers(21);
        var read = await api.ReadOnServerAsync(examId, false, [Photo(2, answers, 3), Photo(1, answers, 3, -2)]); // sayfa sırası önemli değil
        Assert.Equal(answers, read.Answers);
        Assert.Equal((0, "", ""), (read.CopyNo, read.NameImagePng, read.NumberImagePng)); // ad alanı gösterilmedi: başlık ad sanılmasın
        Assert.False(read.FromRoster);
        var saved = await api.SubmitPaperAsync(examId, "6002", null, read.Answers, read.Confidence, null, imageIds: read.ImageIds);
        Assert.Equal("Success", saved.Kind);
        Assert.Contains("Banu Boz", saved.Message);

        var missing = await Assert.ThrowsAsync<ApiException>(() => api.ReadOnServerAsync(examId, false, [Photo(1, answers)]));
        Assert.Contains("Eksik sayfa: 2", missing.Message);
    }
}

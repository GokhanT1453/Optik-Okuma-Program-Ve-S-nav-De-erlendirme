using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.DAL;
using OptikSinav.BLL;
using OptikSinav.BLL.WordPapers;
using SkiaSharp;
using UglyToad.PdfPig;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>
/// Word'den yapıştırılan sorularla sınav, uçtan uca: word-paper.js'in gönderdiği istekler gönderilir, hazırlanan kâğıt doldurulup
/// fotoğraf gibi okutulur.
/// </summary>
public class WordPaperTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient? _http;
    private string _token = "";

    private async Task<HttpClient> LoginAsync(string user)
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = user, ["Password"] = factory.PasswordOf(user) });
        return http;
    }

    private async Task<HttpClient> TeacherAsync()
    {
        if (_http is not null) return _http;
        var http = await LoginAsync("ogretmen");
        _token = TokenOf(await http.GetStringAsync("/Exams/Create"));
        return _http = http;
    }

    private static string TokenOf(string page) => Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private Task<Exam> ExamAsync(int id) => UseAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Exams.AsNoTracking().FirstAsync(e => e.Id == id));
    private Task<WordPaper> PaperAsync(int id) => UseAsync(sp => sp.GetRequiredService<ApplicationDbContext>().WordPapers.AsNoTracking().FirstAsync(e => e.ExamId == id));

    private Task<int> CreateExamAsync(string code) => UseAsync(async sp =>
    {
        var db = sp.GetRequiredService<ApplicationDbContext>();
        var course = new Course { Code = code, Name = "Deneme", Term = "2026-2027 Güz", InstitutionId = db.DemoInstitutionId() };
        foreach (var user in await db.Users.ToListAsync()) course.Assignments.Add(new CourseAssignment { UserId = user.Id });
        var exam = new Exam { Course = course, CreatedById = db.TeacherId(), Title = code, ExamDate = DateTime.Today, SheetType = SheetType.WordKagidi };
        db.Exams.Add(exam);
        foreach (var (number, name) in new[] { ("7001", "Ali Ak"), ("7002", "Banu Boz") })
            if (!await db.Students.AnyAsync(s => s.StudentNumber == number)) db.Students.Add(new Student { StudentNumber = number, FullName = name, InstitutionId = course.InstitutionId });
        await db.SaveChangesAsync();
        return exam.Id;
    });

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(string url, HttpContent? content = null, HttpClient? http = null, string? token = null)
    {
        http ??= await TeacherAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content ?? new FormUrlEncodedContent([]) };
        request.Headers.Add("RequestVerificationToken", token ?? _token);
        var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default);
    }

    private static async Task<JsonElement> OkAsync(Task<(HttpStatusCode Status, JsonElement Body)> request)
    {
        var (status, body) = await request;
        Assert.True(status == HttpStatusCode.OK, $"{status}: {body}");
        return body;
    }

    private static async Task<string> ErrorAsync(Task<(HttpStatusCode Status, JsonElement Body)> request)
    {
        var (status, body) = await request;
        Assert.Equal(HttpStatusCode.BadRequest, status);
        return body.GetProperty("error").GetString()!;
    }

    private static object[] Lines(string text) => [.. text.Split('\n').Select(line => (object)new { runs = line.Length == 0 ? [] : new object[] { new { t = line } } })];

    private Task<(HttpStatusCode Status, JsonElement Body)> SaveAsync(int examId, JsonElement? state, object fields)
    {
        var body = JsonSerializer.SerializeToNode(fields)!.AsObject();
        body["version"] = state?.GetProperty("version").GetString() ?? Guid.Empty.ToString();
        return SendAsync($"/WordPaper/Save/{examId}", JsonContent.Create(body));
    }

    private async Task<JsonElement> SavedAsync(int examId, JsonElement? state, object fields) => (await OkAsync(SaveAsync(examId, state, fields))).GetProperty("state");

    private Task<JsonElement> PickAsync(int examId, JsonElement state, int question, char answer) =>
        SavedAsync(examId, state, new { question, sign = state.GetProperty("questions")[question].GetProperty("sign").GetString(), answer = answer.ToString() });

    private static string AnswersOf(JsonElement state) => string.Concat(state.GetProperty("questions").EnumerateArray().Select(q => q.GetProperty("answer").GetString() ?? "-"));
    private static string? Text(JsonElement row, string name) => row.GetProperty(name).GetString();

    /// <summary>Basılan kâğıdı öğrenci doldurmuş ve biri fotoğrafını çekmiş gibi.</summary>
    private async Task<byte[]> PhotoAsync(int examId, string answers, string number, float rotate = 2)
    {
        var parsed = WordPaperService.Parse(await PaperAsync(examId));
        using var composer = new PaperComposer(parsed, new QuestionSheetHeader("", "Deneme", examId, parsed.Revision), 2, _ => null);
        using var sheet = composer.Bitmap(1, 200, new QuestionSheetFill(answers, number, "Ali Ak", "A"));
        return PhotoSim.Photograph(sheet, rotate, scale: 1.05f);
    }

    private static MultipartFormDataContent Files(string field, params byte[][] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var file in files) form.Add(new ByteArrayContent(file), field, "kagit.jpg");
        return form;
    }

    private const string Five = "1. Bir?\nA) a B) b C) c D) d E) e\n2. İki?\nA) a B) b\n3. Üç?\nA) a B) b C) c D) d\n4. Dört?\nA) a B) b C) c\n5. Beş?\nA) a B) b C) c D) d E) e\n";

    [Fact]
    public async Task Pasted_questions_become_a_paper_that_is_read_and_scored()
    {
        // 1. Sınav formu: seçenek sayısı sorulmaz; kayıttan sonra yapıştırma ekranı açılır
        var http = await TeacherAsync();
        var form = await PageAsync(http, "/Exams/Create");
        Assert.Contains("Word'den yapıştır", form);
        var courseId = await UseAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Courses.Where(c => c.Code == "BIL101").Select(c => c.Id).FirstAsync());
        var created = await http.PostAsync("/Exams/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = _token, ["CourseId"] = $"{courseId}", ["ExamType"] = "0", ["ExamDate"] = "2026-12-29", ["TotalScore"] = "100", ["SheetType"] = "3", ["OptionCount"] = "", ["BookletCount"] = "2", ["PenaltyRule"] = "0", ["ScoringMethod"] = "0"
        }));
        Assert.True(created.StatusCode == HttpStatusCode.Redirect, await created.Content.ReadAsStringAsync());
        var examId = int.Parse(Regex.Match(created.Headers.Location!.ToString(), @"^/WordPaper/Index/(\d+)$").Groups[1].Value);
        Assert.Equal((SheetType.WordKagidi, 1), ((await ExamAsync(examId)).SheetType, (await ExamAsync(examId)).BookletCount));
        Assert.Contains("Soruları Yapıştır", await PageAsync(http, $"/Exams/Details/{examId}"));
        var page = await PageAsync(http, $"/WordPaper/Index/{examId}");
        Assert.Contains("Word'e dönüştür", page);

        // Soru yokken indirilemez ve başlanamaz; telefon uygulamasının açtığı adres de bu ekrana gelir
        Assert.Equal($"/WordPaper/Index/{examId}", (await http.GetAsync($"/WordPaper/Pdf/{examId}")).Headers.Location!.ToString());
        Assert.Contains("Önce soruları yapıştırın", await ErrorAsync(SendAsync($"/WordPaper/Start/{examId}")));
        Assert.Equal($"/WordPaper/Index/{examId}", (await http.GetAsync($"/QuestionPaper/Index/{examId}")).Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.Redirect, (await http.GetAsync($"/Exams/ScanKey/{examId}")).StatusCode); // anahtar okutma ekranı açılmaz

        // 2. Yapıştırma: anahtar satırında 5. soru yok; elle seçilir
        var state = await SavedAsync(examId, null, new { blocks = Lines(Five + "Cevap anahtarı: 1-B 2-A 3-D 4-C") });
        Assert.Equal("BADC-", AnswersOf(state));
        Assert.Contains("5 soru bulundu. 1 sorunun doğru şıkkı seçilmedi.", Text(state, "summary"));
        Assert.Contains("1 sorunun doğru şıkkı seçilmedi: 5", await ErrorAsync(SendAsync($"/WordPaper/Start/{examId}")));
        state = await PickAsync(examId, state, 4, 'E');
        Assert.Equal("BADCE", AnswersOf(state));

        // 3. Ön izleme, PDF ve Word; doğru cevaplar hiçbirinde yok
        foreach (var url in state.GetProperty("pages").EnumerateArray().Concat(state.GetProperty("filledPages").EnumerateArray()))
            Assert.Equal("image/png", (await http.GetAsync(url.GetString())).Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/WordPaper/Page/{examId}?page=2")).StatusCode);
        var pdf = await http.GetAsync($"/WordPaper/Pdf/{examId}");
        Assert.Equal(("application/pdf", $"SinavKagidi_BIL101_{examId}.pdf"), (pdf.Content.Headers.ContentType!.MediaType!, pdf.Content.Headers.ContentDisposition!.FileName!.Trim('"')));
        using (var document = PdfDocument.Open(await pdf.Content.ReadAsByteArrayAsync()))
            Assert.DoesNotContain("evap anahtar", document.GetPage(1).Text);
        var docx = await http.GetAsync($"/WordPaper/Word/{examId}");
        Assert.Equal(WordExporter.ContentType, docx.Content.Headers.ContentType!.MediaType);
        Assert.EndsWith(".docx", docx.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        using (var document = WordprocessingDocument.Open(new MemoryStream(await docx.Content.ReadAsByteArrayAsync()), false))
            Assert.DoesNotContain("evap anahtar", document.MainDocumentPart!.Document!.Body!.InnerText);

        // 4. Onay: seçenek sayısı ve anahtar sorulardan gelir; ayrıca anahtar okutulmaz
        Assert.Equal($"/Exams/Details/{examId}", Text(await OkAsync(SendAsync($"/WordPaper/Start/{examId}")), "url"));
        var exam = await ExamAsync(examId);
        Assert.Equal((ExamStatus.AnahtarOnaylandi, (int?)5, 5), (exam.Status, exam.QuestionCount, exam.OptionCount));
        var details = await PageAsync(http, $"/Exams/Details/{examId}");
        Assert.Contains("Word'den hazırlanan sınav kâğıdı", details);

        // Onaydan sonra değiştirilemez ama indirilebilir
        Assert.Contains("onaylandıktan sonra", await ErrorAsync(SaveAsync(examId, state, new { columns = 1 })));
        page = await PageAsync(http, $"/WordPaper/Index/{examId}");
        Assert.DoesNotContain("id=\"wpStart\"", page);
        Assert.Contains("contenteditable=\"false\"", page);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/WordPaper/Pdf/{examId}")).StatusCode);

        // 5. Öğrenci kâğıdı: tek tek okutma (kaydetmeden önce gösterilen sonuç)
        Assert.Contains("yalnızca ilk sayfasını", await PageAsync(http, $"/Exams/ScanPaper/{examId}"));
        var read = await OkAsync(SendAsync($"/Exams/ReadImage/{examId}?mode=paper", Files("images", await PhotoAsync(examId, "BAD-E", "0000007001"))));
        Assert.Equal(("BAD-E", 5), (Text(read, "answers"), read.GetProperty("questionCount").GetInt32()));

        // 6. Toplu okutma ve puan
        var upload = await OkAsync(SendAsync($"/BulkScan/Upload/{examId}", Files("file", await PhotoAsync(examId, "BADC-", "7001", -3))));
        var token = Text(upload.GetProperty("pages")[0], "token")!;
        var row = await OkAsync(SendAsync($"/BulkScan/Read/{examId}", new FormUrlEncodedContent([new("tokens", token)])));
        Assert.Equal(("ok", "Ali Ak"), (Text(row, "status"), Text(row, "studentName")));
        Assert.Equal("4 D / 0 Y / 1 B", Text(row, "result"));
    }

    [Fact]
    public async Task Picks_follow_their_question_and_stale_paper_is_reported()
    {
        var examId = await CreateExamAsync("WORD2");
        var http = await TeacherAsync();
        var state = await SavedAsync(examId, null, new { blocks = Lines(Five) });
        foreach (var (q, a) in "CBDAE".Select((a, q) => (q, a))) state = await PickAsync(examId, state, q, a);
        Assert.Equal("CBDAE", AnswersOf(state));

        // Kâğıt indirildikten sonra araya soru eklenir: seçimler sorularıyla kayar, eski baskı için uyarı çıkar
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/WordPaper/Pdf/{examId}")).StatusCode);
        var old = await PhotoAsync(examId, "CBDAE", "7001");
        Assert.False(state.GetProperty("stale").GetBoolean());
        state = await SavedAsync(examId, state, new { blocks = Lines("1. Yeni soru?\nA) x B) y\n" + Five) });
        Assert.Equal("-CBDAE", AnswersOf(state));
        Assert.True(state.GetProperty("stale").GetBoolean());

        // Yeni soru silinir; sonra 1. sorunun şıkları yer değiştirir: seçim metniyle birlikte taşınır (c → A)
        state = await SavedAsync(examId, state, new { blocks = Lines(Five) });
        Assert.Equal("CBDAE", AnswersOf(state));
        state = await SavedAsync(examId, state, new { blocks = Lines(Five.Replace("A) a B) b C) c D) d E) e\n2.", "A) c B) b C) a D) d E) e\n2.")) });
        Assert.Equal("ABDAE", AnswersOf(state));
        Assert.Equal(1, (await SavedAsync(examId, state, new { columns = 1 })).GetProperty("columns").GetInt32());

        // Eski sürümle, bilinmeyen soruyla ve olmayan şıkla kayıt reddedilir
        Assert.Contains("başka bir pencerede", await ErrorAsync(SaveAsync(examId, state, new { columns = 2 })));
        state = StateOf(await PageAsync(http, $"/WordPaper/Index/{examId}"));
        Assert.Contains("yeniden seçin", await ErrorAsync(SaveAsync(examId, state, new { question = 1, sign = "yok", answer = "A" })));
        Assert.Contains("böyle bir şık yok", await ErrorAsync(SaveAsync(examId, state, new { question = 1, sign = Text(state.GetProperty("questions")[1], "sign"), answer = "E" })));

        // İndirmeden onay: uyarır. Eski baskı okunur ama satırda uyarı görünür
        var url = Text(await OkAsync(SendAsync($"/WordPaper/Start/{examId}")), "url");
        Assert.Contains("yeniden indirin", await PageAsync(http, url!));
        var upload = await OkAsync(SendAsync($"/BulkScan/Upload/{examId}", Files("file", old)));
        var row = await OkAsync(SendAsync($"/BulkScan/Read/{examId}", new FormUrlEncodedContent([new("tokens", Text(upload.GetProperty("pages")[0], "token")!)])));
        Assert.Contains("değiştirilmeden önce basılmış", Text(row, "message"));

        // Başka sınavın kâğıdı okunmaz
        var other = await CreateExamAsync("WORD2B");
        await SavedAsync(other, null, new { blocks = Lines(Five + "Cevaplar: 1-A 2-A 3-A 4-A 5-A") });
        await OkAsync(SendAsync($"/WordPaper/Start/{other}"));
        Assert.Contains("sınav", await ErrorAsync(SendAsync($"/Exams/ReadImage/{other}?mode=paper", Files("images", old))));
    }

    private static JsonElement StateOf(string page) =>
        JsonDocument.Parse(Regex.Match(page, "id=\"wpState\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value).RootElement;

    [Fact]
    public async Task Pictures_are_stored_with_the_exam_and_missing_ones_are_reported()
    {
        var examId = await CreateExamAsync("WORD3");
        var http = await TeacherAsync();
        var picture = await OkAsync(SendAsync($"/WordPaper/AddImage/{examId}", Files("image", PaperComposerTests.Picture())));
        var file = Text(picture, "file")!;
        Assert.Equal((480, 200), (picture.GetProperty("width").GetInt32(), picture.GetProperty("height").GetInt32()));
        Assert.StartsWith("image/", (await http.GetAsync($"/WordPaper/Image/{examId}?file={file}")).Content.Headers.ContentType!.MediaType);
        foreach (var bad in new[] { "..%2F..%2Ftest.db", "yok.png", "" })
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/WordPaper/Image/{examId}?file={bad}")).StatusCode);
        Assert.NotEmpty(await ErrorAsync(SendAsync($"/WordPaper/AddImage/{examId}", Files("image", "resim degil"u8.ToArray()))));

        var state = await SavedAsync(examId, null, new
        {
            blocks = new object[]
            {
                new { runs = new object[] { new { t = "1. Şekil </script><b>nedir</b>?" } } },
                new { runs = new object[] { new { t = "", img = file, w = 60, h = 25 }, new { t = "", img = "ffffffffffffffffffffffffffffffff.png", w = 60, h = 25 } } },
                new { runs = new object[] { new { t = "A) elips B) [resim]" } } }
            }
        });
        Assert.Contains("Alınamayan resim var (1. soru)", Text(state.GetProperty("notes")[0], "text"));
        var saved = PaperContent.FromJson((await PaperAsync(examId)).ContentJson);
        Assert.Equal(file, Assert.Single(saved[1].Runs!).Image); // bu sınavda olmayan resim atılır

        // Yapıştırılan yazı sayfaya kod olarak karışmaz
        var page = await PageAsync(http, $"/WordPaper/Index/{examId}");
        Assert.DoesNotContain("</script><b>nedir", page);

    }

    [Fact]
    public async Task Broken_or_long_text_is_not_printed()
    {
        var examId = await CreateExamAsync("WORD4");
        var state = await SavedAsync(examId, null, new { blocks = Lines("Bu yazıda soru yok") });
        Assert.StartsWith("Soru bulunamadı", Text(state, "summary"));
        Assert.False(state.GetProperty("canPrint").GetBoolean());

        state = await SavedAsync(examId, state, new { blocks = Lines("1. Tek şıklı soru?\nA) bir\n2. İki?\nA) a B) b") });
        Assert.False(state.GetProperty("canPrint").GetBoolean());
        Assert.Contains(state.GetProperty("notes").EnumerateArray(), n => n.GetProperty("error").GetBoolean());
        Assert.NotEmpty(await ErrorAsync(SendAsync($"/WordPaper/Start/{examId}")));
        Assert.Equal(HttpStatusCode.Redirect, (await (await TeacherAsync()).GetAsync($"/WordPaper/Word/{examId}")).StatusCode);

        // 60 sorudan fazlası basılamaz
        state = await SavedAsync(examId, state, new { blocks = Lines(string.Join('\n', Enumerable.Range(1, 61).Select(i => $"{i}. Soru?\nA) a B) b"))) });
        Assert.False(state.GetProperty("canPrint").GetBoolean());

        Assert.Contains("çok uzun", await ErrorAsync(SaveAsync(examId, state, new { blocks = Lines("1. " + new string('a', 310_000)) })));
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync($"/WordPaper/Save/{examId}", JsonContent.Create("bozuk"))).Status);
    }

    [Fact]
    public async Task Only_the_teacher_of_the_exam_reaches_the_paper()
    {
        var examId = await CreateExamAsync("WORD5");
        await SavedAsync(examId, null, new { blocks = Lines(Five) });

        // Yönetici sınavlara giremez; kontrol görevlisi kâğıdı hazırlayamaz
        foreach (var user in new[] { "yonetici", "kontrol" })
        {
            var http = await LoginAsync(user);
            foreach (var path in new[] { "Index", "Pdf", "Word" })
            {
                var response = await http.GetAsync($"/WordPaper/{path}/{examId}");
                Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden || response.Headers.Location?.ToString().Contains("AccessDenied") == true, $"{user} {path}: {response.StatusCode} {response.Headers.Location}");
            }
        }

        // Başka öğretmenin sınavı yok gibidir
        await UseAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            await db.Exams.Where(e => e.Id == examId).ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedById, db.Users.First(u => u.UserName == "kontrol").Id));
            return 0;
        });
        var teacher = await TeacherAsync();
        foreach (var path in new[] { "Index", "Page", "Pdf", "Word", "Image" })
            Assert.Equal(HttpStatusCode.NotFound, (await teacher.GetAsync($"/WordPaper/{path}/{examId}?page=1&file=x.png")).StatusCode);
        foreach (var path in new[] { "Save", "Start" })
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync($"/WordPaper/{path}/{examId}", JsonContent.Create(new { version = Guid.Empty }))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync($"/WordPaper/AddImage/{examId}", Files("image", PaperComposerTests.Picture()))).Status);
    }

    [Fact]
    public async Task Phone_app_reads_the_paper_like_a_saved_template()
    {
        var examId = await CreateExamAsync("WORD6");
        var api = factory.NewClient();
        await api.LoginAsync("ogretmen", factory.PasswordOf("ogretmen"));

        // Anahtar okutulmaz: uygulama soru kâğıdı ekranını açar
        var detail = await api.GetExamAsync(examId);
        Assert.True(detail.Exam is { IsTemplate: true, IsServerRead: true, PageCount: null });
        Assert.Equal([ExamActions.QuestionPaper], detail.AllowedActions);
        Assert.Equal("Error", (await api.SubmitAnswerKeyAsync(examId, "ABCDE", null, null)).Kind);

        await SavedAsync(examId, null, new { blocks = Lines(Five + "Cevaplar: 1-A 2-B 3-C 4-A 5-E") });
        await OkAsync(SendAsync($"/WordPaper/Start/{examId}"));
        detail = await api.GetExamAsync(examId);
        Assert.Contains(ExamActions.ScanPaper, detail.AllowedActions);
        Assert.DoesNotContain(ExamActions.ScanKey, detail.AllowedActions);
        Assert.Equal((210d, 297d), (detail.Camera!.Width, detail.Camera.Height));

        var read = await api.ReadOnServerAsync(examId, isAnswerKey: false, [await PhotoAsync(examId, "ABCAD", "7002")]);
        Assert.Equal(("ABCAD", "7002"), (read.Answers, read.StudentNumber));
        Assert.NotEmpty(read.NameImagePng);
        using (var name = SKBitmap.Decode(Convert.FromBase64String(read.NameImagePng))) Assert.True(name.Width > name.Height);
        var result = await api.SubmitPaperAsync(examId, read.StudentNumber, null, read.Answers, read.Confidence, null, imageIds: read.ImageIds);
        Assert.Equal("Success", result.Kind);
        Assert.Contains("Banu Boz", result.Message);
        Assert.Contains("puan 80", result.Message);
    }

    [Fact]
    public async Task Reopened_key_can_be_edited_and_approved_again()
    {
        var examId = await CreateExamAsync("WORD7");
        var http = await TeacherAsync();
        var state = await SavedAsync(examId, null, new { blocks = Lines(Five + "Cevaplar: 1-A 2-B 3-C 4-A 5-E") });
        await OkAsync(SendAsync($"/WordPaper/Start/{examId}"));
        await UseAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var result = await sp.GetRequiredService<ExamProcessingService>().ReopenAnswerKeyAsync(await db.Exams.FirstAsync(e => e.Id == examId));
            Assert.True(result.Succeeded, result.Message);
            return 0;
        });

        // Soru eklenir, bir cevap değişir; onaylanınca soru sayısı ve anahtar yenilenir
        state = await SavedAsync(examId, state, new { blocks = Lines(Five + "6. Altı?\nA) a B) b\nCevaplar: 1-A 2-B 3-C 4-A 5-E 6-B") });
        state = await PickAsync(examId, state, 0, 'D');
        await OkAsync(SendAsync($"/WordPaper/Start/{examId}"));
        var exam = await ExamAsync(examId);
        Assert.Equal((ExamStatus.AnahtarOnaylandi, (int?)6), (exam.Status, exam.QuestionCount));
        Assert.Equal("DBCAEB", await UseAsync(async sp => string.Concat(await sp.GetRequiredService<ApplicationDbContext>().ExamQuestions
            .Where(q => q.ExamId == examId).OrderBy(q => q.Number).Select(q => q.CorrectOption).ToListAsync())));

        // Düz optik form bu sınava uygun değildir
        Assert.Equal(HttpStatusCode.Redirect, (await http.GetAsync($"/Exams/Form/{examId}")).StatusCode);
    }
}

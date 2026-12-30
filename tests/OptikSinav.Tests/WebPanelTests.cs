using System.Net;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Entities;
using OptikSinav.DAL;
using OptikSinav.BLL;

namespace OptikSinav.Tests;

/// <summary>Web panelinin yeni ekranları tarayıcı gibi (çerezli giriş + form gönderimi) sınanır.</summary>
public class WebPanelTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Key = "BDACEABDCECABEDDEBAC"; // 20 soru

    /// <summary>Oturumlar testler arasında paylaşılır; her testte yeniden giriş, giriş deneme sınırına takılır.</summary>
    private static readonly Dictionary<string, HttpClient> Sessions = [];

    private async Task<HttpClient> LoginAsync(string user)
    {
        if (Sessions.TryGetValue(user, out var session)) return session;
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var response = await PostAsync(http, "/Account/Login", "/Account/Login",
            new() { ["UserNameOrEmail"] = user, ["Password"] = factory.PasswordOf(user) });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return Sessions[user] = http;
    }

    /// <summary>Formun bulunduğu sayfadan doğrulama jetonunu alıp gönderir.</summary>
    internal static async Task<HttpResponseMessage> PostAsync(HttpClient http, string page, string action,
        Dictionary<string, string> fields, (string Field, string Name, byte[] Bytes)? file = null)
    {
        var html = await http.GetStringAsync(page);
        var form = new MultipartFormDataContent
        {
            { new StringContent(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value), "__RequestVerificationToken" }
        };
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        if (file is { } f) form.Add(new ByteArrayContent(f.Bytes), f.Field, f.Name);
        return await http.PostAsync(action, form);
    }

    internal static async Task<string> PageAsync(HttpClient http, string url)
    {
        var response = await http.GetAsync(url);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {response.StatusCode}");
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<T> DbAsync<T>(Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    internal static Dictionary<string, string> ExamFields(int courseId, string type = "AraSinav", string sequence = "") => new()
    {
        ["CourseId"] = courseId.ToString(), ["ExamType"] = type,
        ["Sequence"] = sequence, ["TitleNote"] = "", ["ExamDate"] = "2026-12-22", ["OptionCount"] = "5", ["TotalPoints"] = "100",
        ["ScoringMethod"] = "YanlisGoturmez", ["SheetType"] = "OptikForm"
    };

    [Fact]
    public async Task Exam_name_comes_from_the_assigned_course_and_type()
    {
        const string university = DbSeeder.DemoInstitution, department = "Bilgisayar Programcılığı"; // üniversite sorulmaz, yöneticinin kurumudur
        const string title = $"{university}, {department} Bölümü, Matematik Dersi Vize Sınavı";
        var admin = await LoginAsync("yonetici");
        var http = await LoginAsync("ogretmen");
        var teacherId = await DbAsync(db => db.Users.Where(u => u.UserName == "ogretmen").Select(u => u.Id).SingleAsync());

        // Dersi yönetici ekler ve öğretim elemanına atar; öğretim elemanının sınav formunda görünür. Gönderilen üniversite dikkate alınmaz.
        Assert.DoesNotContain("name=\"University\"", await PageAsync(admin, "/Courses/Create"));
        var saved = await PostAsync(admin, "/Courses/Create", "/Courses/Create", new()
        {
            ["Code"] = "mat101", ["Name"] = "Matematik", ["Term"] = "2026-2027 Güz", ["University"] = "Başka Üniversite", ["Department"] = department, ["TeacherId"] = teacherId
        });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var courseId = int.Parse(saved.Headers.Location!.ToString().Split('/')[^1]);
        var formUrl = $"/Exams/Create?courseId={courseId}";
        var form = await PageAsync(http, formUrl);
        Assert.Matches($"<option value=\"{courseId}\"[^>]* selected=\"selected\">Matematik", form);
        Assert.Contains($"<optgroup label=\"{university}, {department}\">", form);

        // Canlı ad ön izlemesi ile kaydedilen ad aynıdır
        Assert.Equal(title, await http.GetStringAsync($"/Exams/PreviewTitle?courseId={courseId}&examType=AraSinav"));
        var created = await PostAsync(http, formUrl, "/Exams/Create", ExamFields(courseId));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        var examId = int.Parse(created.Headers.Location!.ToString().Split('/')[^1]);
        Assert.Equal(title, await DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.Title).SingleAsync()));

        // Aynı seçimler aynı adı verir: reddedilir, "kaçıncı" ile ayrılır
        var repeated = await PostAsync(http, formUrl, "/Exams/Create", ExamFields(courseId));
        Assert.Contains("aynı adlı bir sınavınız var", WebUtility.HtmlDecode(await repeated.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(http, formUrl, "/Exams/Create", ExamFields(courseId, sequence: "2"))).StatusCode);

        // Düzenleme: tür değişince ad da değişir
        var edited = await PostAsync(http, $"/Exams/Edit/{examId}", $"/Exams/Edit/{examId}", ExamFields(courseId, type: "Final"));
        Assert.Equal(HttpStatusCode.Redirect, edited.StatusCode);
        Assert.EndsWith("Matematik Dersi Final Sınavı", await DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.Title).SingleAsync()));

        // Başka bölümde aynı ders kodu olabilir, aynı bölümde olamaz
        Dictionary<string, string> Course(string dep) => new() { ["Code"] = "MAT101", ["Name"] = "Matematik", ["Term"] = "2026-2027 Güz", ["Department"] = dep };
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, "/Courses/Create", "/Courses/Create", Course("Elektrik"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, "/Courses/Create", "/Courses/Create", Course("BİLGİSAYAR programcılığı"))).StatusCode);
    }

    [Fact]
    public async Task Exam_can_be_created_for_an_old_course_without_a_department()
    {
        var http = await LoginAsync("ogretmen");
        int courseId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var teacher = await db.Users.FirstAsync(u => u.UserName == "ogretmen");
            var course = new Course { Code = "ESKI1", Name = "Fizik", Term = "2026-2027 Güz", InstitutionId = db.DemoInstitutionId(), Assignments = { new CourseAssignment { UserId = teacher.Id } } };
            db.Courses.Add(course);
            await db.SaveChangesAsync();
            courseId = course.Id;
        }

        Assert.Contains("Bölümü girilmemiş dersler", await PageAsync(http, "/Exams/Create"));
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(http, "/Exams/Create", "/Exams/Create", ExamFields(courseId))).StatusCode);
        Assert.Equal("Demo Üniversitesi, Fizik Dersi Vize Sınavı", await DbAsync(db => db.Exams.Where(e => e.CourseId == courseId).Select(e => e.Title).SingleAsync()));

        // Bölümü yönetici ders formundan ekler; listede olmayan ad da girilebilir
        var admin = await LoginAsync("yonetici");
        Dictionary<string, string> Fields(string department) => new() { ["Code"] = "ESKI1", ["Name"] = "Fizik", ["Term"] = "2026-2027 Güz", ["Department"] = department };
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, $"/Courses/Edit/{courseId}", $"/Courses/Edit/{courseId}", Fields(""))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, $"/Courses/Edit/{courseId}", $"/Courses/Edit/{courseId}", Fields("Yeni Açılan Bölüm"))).StatusCode);
        Assert.StartsWith("Demo Üniversitesi, Yeni Açılan Bölüm", await http.GetStringAsync($"/Exams/PreviewTitle?courseId={courseId}&examType=Final"));
        Assert.Matches("<option value=\"Yeni Açılan Bölüm\" selected", await PageAsync(admin, $"/Courses/Edit/{courseId}"));
    }

    [Fact]
    public async Task Topics_are_uploaded_grouped_and_reported_per_student()
    {
        var examId = await CreateReadExamAsync("KONU1", [("1001", "Ali Ak", Key), ("1002", "Banu Boz", "BDACEABDCE----------"), ("1003", "Can Cam", "CEBDAABDCECABEDDEBAC")]);
        var courseId = await DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync());
        var http = await LoginAsync("ogretmen");

        // 1) Konular derse metin olarak yüklenir
        await PostAsync(http, $"/Courses/Details/{courseId}", $"/Topics/Add?courseId={courseId}", new() { ["topicText"] = "1. Limit\n2. Türev" });
        var topics = await DbAsync(db => db.CourseTopics.Where(t => t.CourseId == courseId).OrderBy(t => t.SortOrder).ToListAsync());
        Assert.Equal(["Limit", "Türev"], topics.Select(t => t.Name));

        // 2) Ekrandan gruplama: 1-5 Limit, 6-10 Türev
        var picked = string.Join(",", Enumerable.Range(1, 10).Select(q => $"{q}:{topics[q <= 5 ? 0 : 1].Id}"));
        await PostAsync(http, $"/Topics/Exam/{examId}", $"/Topics/Exam/{examId}", new() { ["assignments"] = picked });

        // 3) Excel'den: İntegral 11-19, 99. soru sınavda yok. "11-12" Excel'in tarihe çevirdiği hücre gibi verilir.
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet();
        sheet.Cell(1, 1).Value = "Soru"; sheet.Cell(1, 2).Value = "Konu";
        sheet.Cell(2, 1).Value = new DateTime(2026, 12, 11); sheet.Cell(2, 2).Value = "İntegral";
        sheet.Cell(3, 1).Value = "13-19"; sheet.Cell(3, 2).Value = "İntegral";
        sheet.Cell(4, 1).Value = 99; sheet.Cell(4, 2).Value = "İntegral";
        using var file = new MemoryStream();
        book.SaveAs(file);
        await PostAsync(http, $"/Topics/Exam/{examId}", $"/Topics/Exam/{examId}", new() { ["assignments"] = picked }, ("topicFile", "konular.xlsx", file.ToArray()));
        Assert.Contains("atlandı", await PageAsync(http, $"/Topics/Exam/{examId}"));
        Assert.Equal(19, await DbAsync(db => db.ExamQuestionTopics.CountAsync(q => q.ExamId == examId)));

        // 4) Rapor
        using (var scope = factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var exam = await sp.GetRequiredService<ApplicationDbContext>().Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId);
            var report = await sp.GetRequiredService<ReportService>().BuildAsync(exam);
            Assert.Equal(1, report.Topics.UngroupedQuestions);
            Assert.Equal(["Limit", "Türev", "İntegral"], report.Topics.Topics.Select(t => t.Name));
            double[] Rates(string number) => report.Topics.Topics.Select(t => report.Topics.Students.Single(s => s.StudentNumber == number).Topics[t.Id].Rate).ToArray();
            Assert.Equal([100, 100, 100], Rates("1001"));
            Assert.Equal([100, 100, 0], Rates("1002"));
            Assert.Equal([0, 100, 100], Rates("1003"));

            using var excel = new XLWorkbook(new MemoryStream(sp.GetRequiredService<ReportService>().ToExcel(report)));
            Assert.Equal("İntegral", excel.Worksheet("Konu Analizi").Cell(4, 1).GetString());
            Assert.Equal(3, excel.Worksheet("Öğrenci Konu Analizi").RangeUsed()!.RowCount() - 1);
        }

        // 5) Öğrenci karnesi
        var paperId = await DbAsync(db => db.StudentExamPapers.Where(p => p.ExamId == examId && p.ReadStudentNumber == "1003").Select(p => p.Id).SingleAsync());
        var card = await PageAsync(http, $"/Reports/Student/{examId}?paperId={paperId}");
        Assert.Contains("Can Cam", card);
        Assert.Contains("Çalışmalı", card);
        Assert.Contains("Konu Analizi", await PageAsync(http, $"/Reports/Exam/{examId}"));

        // 6) Konu silinince soruları gruptan çıkar, puanlar değişmez
        await PostAsync(http, $"/Courses/Details/{courseId}", $"/Topics/Delete/{topics[0].Id}", []);
        Assert.Equal(14, await DbAsync(db => db.ExamQuestionTopics.CountAsync(q => q.ExamId == examId)));
        Assert.Equal(3, await DbAsync(db => db.ExamResults.CountAsync(r => r.ExamId == examId)));
    }

    [Fact]
    public async Task Similar_papers_are_shown_only_to_exam_managers()
    {
        var (key, answers) = SimilarityTests.HonestClass(3, 20, 40, level: 0);
        answers[7] = answers[3];
        var examId = await CreateReadExamAsync("KOPYA1", answers.Select((a, i) => ($"20{i:00}", $"Öğrenci {(char)('A' + i)}", a)).ToList(), key);

        var teacher = await LoginAsync("ogretmen");
        var page = await PageAsync(teacher, $"/Reports/Similarity/{examId}");
        Assert.Contains("kopya kanıtı değildir", page);
        Assert.Contains("Yüksek benzerlik", page);
        var link = Regex.Match(page, @"/Reports/Compare/\d+\?a=\d+&b=\d+").Value;
        var compare = await PageAsync(teacher, link);
        Assert.Contains("Öğrenci D ve Öğrenci H", compare);

        // Öğrenci ve kontrol görevlisi şüphe bilgisini göremez
        foreach (var user in new[] { "ogrenci", "kontrol" })
        {
            var other = await (await LoginAsync(user)).GetAsync($"/Reports/Similarity/{examId}");
            Assert.Equal(HttpStatusCode.Redirect, other.StatusCode);
            Assert.Contains("AccessDenied", other.Headers.Location!.ToString());
        }
    }

    [Fact]
    public async Task Report_and_panel_show_score_distribution_pass_counts_and_averages()
    {
        // Doğru sayısı → puan (soru başına 5): 1→5, 4→20, 5→25, 12→60, 13→65, 20→100. Tam sınırdaki 20 ve 60 alttaki aralığa girer.
        int[] correct = [1, 4, 5, 12, 13, 20];
        var examId = await CreateReadExamAsync("GRAFIK1", correct.Select((c, i) => ($"200{i}", $"Öğrenci {i}", Key[..c] + new string('-', 20 - c))).ToList());
        using (var scope = factory.Services.CreateScope())
        {
            var exam = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId);
            var report = await scope.ServiceProvider.GetRequiredService<ReportService>().BuildAsync(exam);
            Assert.Equal([new(0, 20, 2), new(21, 40, 1), new(41, 60, 1), new(61, 80, 1), new(81, 100, 1)], report.ScoreBands());
        }

        var http = await LoginAsync("ogretmen");
        var page = await PageAsync(http, $"/Reports/Exam/{examId}");
        Assert.Contains("0-20 puan: 2 öğrenci, 21-40 puan: 1 öğrenci", page);
        Assert.Contains("id=\"passedCount\">3<", page); // geçme notu başlangıçta toplam puanın yarısı
        Assert.Contains("id=\"failedCount\">3<", page);
        Assert.Contains("En çok zorlanılan sorular", page); // sorular konulara gruplanmadı

        // Panelde yalnızca kesinleşen sınavların ortalaması görünür
        Assert.DoesNotContain($"/Reports/Exam/{examId}\"", await PageAsync(http, "/"));
        await DbAsync(db => db.Exams.Where(e => e.Id == examId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExamStatus.Kesinlesti)));
        var panel = await PageAsync(http, "/");
        Assert.Contains($"/Reports/Exam/{examId}\"", panel);
        Assert.Contains("%45,8", panel); // (5+20+25+60+65+100) / 6
    }

    [Fact]
    public async Task Report_without_results_opens_without_charts()
    {
        var examId = await CreateReadExamAsync("GRAFIK2", []);
        await DbAsync(db => db.Exams.Where(e => e.Id == examId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExamStatus.OkumaDevamEdiyor)));
        var page = await PageAsync(await LoginAsync("ogretmen"), $"/Reports/Exam/{examId}");
        Assert.DoesNotContain("chart-card", page);
        Assert.DoesNotContain("passMark\"", page);
    }

    [Theory]
    [InlineData("yonetici", "Panel,Dersler,Kullanıcılar,İşlem Kayıtları")]
    [InlineData("ogretmen", "Panel,Dersler,Sınavlar,Kontrol Kuyruğu,Optik Şablonları,Raporlar")]
    [InlineData("kontrol", "Panel,Dersler,Sınavlar,Kontrol Kuyruğu,Raporlar")]
    [InlineData("ogrenci", "Sonuçlarım", "/MyResults")]
    public async Task Menu_shows_only_the_pages_the_role_can_open(string user, string expected, string home = "/")
    {
        var http = await LoginAsync(user);
        var links = Regex.Matches(await PageAsync(http, home), "<a class=\"rail-link[^>]*href=\"([^\"]+)\"[^>]*>.*?<span class=\"rail-label\">([^<]+)</span>", RegexOptions.Singleline);
        Assert.Equal(expected.Split(','), links.Select(l => l.Groups[2].Value));
        foreach (var url in links.Select(l => l.Groups[1].Value)) Assert.Contains("aria-current=\"page\"", await PageAsync(http, url));
    }

    /// <summary>login-bubbles.js bu iki yanıta güvenir: hatalı giriş aynı sayfayı hata kutusuyla, doğru giriş yönlendirme döndürür.</summary>
    [Fact]
    public async Task Login_page_returns_errors_in_place_and_redirects_to_the_requested_page()
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        const string page = "/Account/Login?returnUrl=%2FCourses";
        var html = await PageAsync(http, page);
        Assert.DoesNotContain("alert-danger", html);
        foreach (var file in Regex.Matches(html, "(?:href|src)=\"(/[^\"]+\\.(?:css|js)[^\"]*)\"").Select(m => m.Groups[1].Value))
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(file)).StatusCode);

        var wrong = await PostAsync(http, page, "/Account/Login", new() { ["UserNameOrEmail"] = "olmayan-kisi", ["Password"] = "Yanlis-Deneme-1", ["ReturnUrl"] = "/Courses" });
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        var again = WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync());
        Assert.Matches("(?s)class=\"login-alerts\">.*role=\"alert\".*şifre hatalı.*<form", again);
        Assert.Contains("value=\"olmayan-kisi\"", again);
        Assert.DoesNotContain("Yanlis-Deneme-1", again); // şifre sayfaya geri yazılmaz

        async Task<string> TargetAsync(string returnUrl)
        {
            var other = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
            var response = await PostAsync(other, page, "/Account/Login", new() { ["UserNameOrEmail"] = "kontrol", ["Password"] = factory.PasswordOf("kontrol"), ["ReturnUrl"] = returnUrl });
            return response.Headers.Location!.ToString();
        }
        Assert.Equal("/Courses", await TargetAsync("/Courses"));
        Assert.Equal("/", await TargetAsync("//baska-site.example")); // başka siteye yönlendirilmez
    }

    private Task<int> CreateReadExamAsync(string code, IReadOnlyList<(string Number, string Name, string Answers)> papers, string key = Key) =>
        CreateReadExamAsync(factory, code, papers, key);

    /// <summary>Demo öğretim elemanının, anahtarı onaylı ve kâğıtları puanlanmış sınavı. Bütün kullanıcılar derse atanır.</summary>
    internal static async Task<int> CreateReadExamAsync(ApiFactory factory, string code, IReadOnlyList<(string Number, string Name, string Answers)> papers, string key = Key)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var processing = scope.ServiceProvider.GetRequiredService<ExamProcessingService>();
        var course = new Course { Code = code, Name = "Deneme", Term = "2026-2027 Güz", InstitutionId = db.DemoInstitutionId() };
        foreach (var user in await db.Users.ToListAsync()) course.Assignments.Add(new CourseAssignment { UserId = user.Id });
        var exam = new Exam { Course = course, CreatedById = db.TeacherId(), Title = code, ExamDate = DateTime.Today, Status = ExamStatus.AnahtarBekleniyor };
        db.Exams.Add(exam);
        await db.SaveChangesAsync();

        Assert.True((await processing.ScanAnswerKeyAsync(exam, key, ScanSource.ManuelGiris, null, null)).Succeeded);
        Assert.True((await processing.ApproveAnswerKeyAsync(exam, null)).Succeeded);
        foreach (var (number, name, answers) in papers)
            Assert.Equal(ResultKind.Success, (await processing.ScanPaperAsync(exam, number, name, answers, ScanSource.ManuelGiris, null, null)).Kind);
        return exam.Id;
    }
}

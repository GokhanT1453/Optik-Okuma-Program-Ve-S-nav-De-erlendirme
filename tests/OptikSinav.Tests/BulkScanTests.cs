using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.DAL;
using OptikSinav.BLL;
using OptikSinav.BLL.Freeform;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>Toplu okutma: bulk-scan.js'in yaptığı istekler (yükle → oku → eksiği tamamla) aynı sırayla gönderilir.</summary>
public class BulkScanTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Key = "BDACEABDCECABEDDEBAC"; // 20 soru
    private HttpClient? _http;

    private async Task<HttpClient> TeacherAsync()
    {
        if (_http is not null) return _http;
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = "ogretmen", ["Password"] = factory.PasswordOf("ogretmen") });
        return _http = http;
    }

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private Task<int> CreateExamAsync(string code, int booklets = 1, SheetType type = SheetType.OptikForm) => UseAsync(async sp =>
    {
        var db = sp.GetRequiredService<ApplicationDbContext>();
        var processing = sp.GetRequiredService<ExamProcessingService>();
        var course = new Course { Code = code, Name = "Deneme", Term = "2026-2027 Güz", InstitutionId = db.DemoInstitutionId() };
        foreach (var user in await db.Users.ToListAsync()) course.Assignments.Add(new CourseAssignment { UserId = user.Id });
        var exam = new Exam { Course = course, CreatedById = db.TeacherId(), Title = code, ExamDate = DateTime.Today, Status = ExamStatus.AnahtarBekleniyor, BookletCount = booklets, SheetType = type };
        db.Exams.Add(exam);
        foreach (var (number, name) in new[] { ("5001", "Ali Ak"), ("5002", "Banu Boz"), ("5003", "Can Cam") })
            if (!await db.Students.AnyAsync(s => s.StudentNumber == number)) db.Students.Add(new Student { StudentNumber = number, FullName = name, InstitutionId = course.InstitutionId });
        await db.SaveChangesAsync();
        if (type == SheetType.SerbestKagit) return exam.Id;
        foreach (var booklet in Booklets.Letters(booklets))
            Assert.True((await processing.ScanAnswerKeyAsync(exam, Key, ScanSource.ManuelGiris, null, null, booklet: booklet)).Succeeded);
        Assert.True((await processing.ApproveAnswerKeyAsync(exam, null)).Succeeded);
        return exam.Id;
    });

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(int examId, string action, Dictionary<string, string> fields, (string, string, byte[])? file = null)
    {
        var response = await PostAsync(await TeacherAsync(), "/Exams/Create", $"/BulkScan/{action}/{examId}", fields, file);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default);
    }

    private async Task<List<JsonElement>> UploadAsync(int examId, string name, byte[] bytes)
    {
        var (status, body) = await SendAsync(examId, "Upload", [], ("file", name, bytes));
        Assert.True(status == HttpStatusCode.OK, body.ToString());
        return [.. body.GetProperty("pages").EnumerateArray()];
    }

    private static string? Text(JsonElement row, string name) => row.GetProperty(name).GetString();
    private async Task<JsonElement> ReadAsync(int examId, JsonElement page) => (await SendAsync(examId, "Read", new() { ["tokens"] = Text(page, "token")! })).Body;

    /// <summary>Tarayıcıdan çıkmış gibi düz, 200 dpi kâğıt.</summary>
    private static SKBitmap Scan(int examId, string answers, string? number, char? booklet = null, int booklets = 1) =>
        FormRenderer.RenderBitmap(new FormHeader("BIL101", "Vize", examId, booklets), 5, new FormFill(answers, number, Booklet: booklet), dpi: 200);

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format)
    {
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(format, 85).ToArray();
    }

    private static byte[] Pdf(params Action<XGraphics, PdfPage>[] pages)
    {
        using var document = new PdfDocument();
        foreach (var draw in pages)
        {
            var page = document.AddPage();
            (page.Width, page.Height) = (XUnit.FromMillimeter(210), XUnit.FromMillimeter(297));
            using var g = XGraphics.FromPdfPage(page);
            draw(g, page);
        }
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    private static Action<XGraphics, PdfPage> Full(byte[] image) => (g, p) =>
    {
        using var x = XImage.FromStream(new MemoryStream(image));
        g.DrawImage(x, 0, 0, p.Width.Point, p.Height.Point);
    };

    [Fact]
    public async Task Scanner_pdf_is_split_read_and_saved_page_by_page()
    {
        var examId = await CreateExamAsync("TOPLU1");
        using var first = Scan(examId, Key, "5001");
        using var second = Scan(examId, "BDACEABDCECABEDDEB--", "5002");
        using var third = Scan(examId, Key, "5003");
        using var blank = new SKBitmap(1654, 2339);
        blank.Erase(new SKColor(246, 246, 243));

        // JPEG sayfa, boş arka yüz, sıkıştırılmış ham görüntü (PNG), iki şeride bölünmüş sayfa, görüntüsüz sayfa
        var pdf = Pdf(Full(Encode(first, SKEncodedImageFormat.Jpeg)), Full(Encode(blank, SKEncodedImageFormat.Jpeg)), Full(Encode(second, SKEncodedImageFormat.Png)),
            (g, p) =>
            {
                for (var half = 0; half < 2; half++)
                {
                    using var strip = new SKBitmap();
                    Assert.True(third.ExtractSubset(strip, SKRectI.Create(0, half * third.Height / 2, third.Width, third.Height / 2)));
                    using var x = XImage.FromStream(new MemoryStream(Encode(strip, SKEncodedImageFormat.Jpeg)));
                    g.DrawImage(x, 0, half * p.Height.Point / 2, p.Width.Point, p.Height.Point / 2);
                }
            },
            (g, p) => g.DrawRectangle(XBrushes.Black, 50, 50, 100, 100));

        var pages = await UploadAsync(examId, "tarama.pdf", pdf);
        Assert.Equal(["tarama.pdf, 1. sayfa", "tarama.pdf, 2. sayfa", "tarama.pdf, 3. sayfa", "tarama.pdf, 4. sayfa", "tarama.pdf, 5. sayfa"], pages.Select(p => Text(p, "name")));
        Assert.Equal([true, false, true, true, false], pages.Select(p => Text(p, "token") is not null));
        Assert.True(pages[1].GetProperty("blank").GetBoolean());
        Assert.Contains("görüntü yok", Text(pages[4], "error"));

        var rows = new List<JsonElement>();
        foreach (var page in pages.Where(p => Text(p, "token") is not null)) rows.Add(await ReadAsync(examId, page));
        Assert.Equal(["ok", "ok", "ok"], rows.Select(r => Text(r, "status")));
        Assert.Equal(["Ali Ak", "Banu Boz", "Can Cam"], rows.Select(r => Text(r, "studentName"))); // ad öğrenci kaydından
        Assert.Equal(["100", "90", "100"], rows.Select(r => Text(r, "score")));

        // Kâğıt görüntüsü kayda bağlandı, geçici sayfalar silindi
        var http = await TeacherAsync();
        Assert.Equal("image/jpeg", (await http.GetAsync(Text(rows[0], "imageUrl"))).Content.Headers.ContentType!.MediaType);
        Assert.Empty(Directory.GetFiles(Path.Combine(factory.TempDir, "bulk", $"{examId}")));

        // Aynı PDF yeniden yüklenirse kâğıtlar ikinci kez kaydedilmez
        foreach (var page in (await UploadAsync(examId, "tarama-kopya.pdf", pdf)).Where(p => Text(p, "token") is not null))
            Assert.Equal("skipped", Text(await ReadAsync(examId, page), "status"));
        Assert.Equal(3, await UseAsync(sp => sp.GetRequiredService<ApplicationDbContext>().StudentExamPapers.CountAsync(p => p.ExamId == examId)));
    }

    [Fact]
    public async Task Missing_details_are_completed_on_the_same_page()
    {
        var examId = await CreateExamAsync("TOPLU2", booklets: 2);
        var http = await TeacherAsync();
        Assert.Contains($"/BulkScan/Index/{examId}", (await PageAsync(http, $"/Exams/Details/{examId}")).Replace("/BulkScan?id=", "/BulkScan/Index/"));
        var page = await PageAsync(http, $"/BulkScan/Index/{examId}");
        Assert.Contains("data-booklets=\"AB\"", page);

        // Yeni öğrenci: adı el yazısı olduğu için ekranda yazılır
        var photo = OmrEngineTests.Photo(new FormFill(Key, "7001", "ECE ER", Booklet: 'B'), rotateDegrees: 4, examId: examId, bookletCount: 2);
        var row = await ReadAsync(examId, (await UploadAsync(examId, "IMG_1.jpg", photo))[0]);
        Assert.Equal(("review", "7001", "B"), (Text(row, "status"), Text(row, "studentNumber"), Text(row, "booklet")));
        Assert.Equal((true, false, false), (row.GetProperty("needsName").GetBoolean(), row.GetProperty("needsNumber").GetBoolean(), row.GetProperty("needsBooklet").GetBoolean()));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(Text(row, "nameImageUrl"))).StatusCode);
        var paperId = row.GetProperty("paperId").GetInt32().ToString();
        row = (await SendAsync(examId, "Fix", new() { ["paperId"] = paperId, ["studentName"] = "Ece Er" })).Body;
        Assert.Equal(("ok", "Ece Er", "B", "100"), (Text(row, "status"), Text(row, "studentName"), Text(row, "booklet"), Text(row, "score")));

        // Kitapçık türü işaretlenmemiş
        photo = OmrEngineTests.Photo(new FormFill(Key, "5001"), rotateDegrees: -3, examId: examId, bookletCount: 2);
        row = await ReadAsync(examId, (await UploadAsync(examId, "IMG_2.jpg", photo))[0]);
        Assert.True(row.GetProperty("needsBooklet").GetBoolean());
        row = (await SendAsync(examId, "Fix", new() { ["paperId"] = $"{row.GetProperty("paperId").GetInt32()}", ["booklet"] = "A" })).Body;
        Assert.Equal(("ok", "Ali Ak", "A"), (Text(row, "status"), Text(row, "studentName"), Text(row, "booklet")));
    }

    [Fact]
    public async Task Unreadable_and_foreign_files_do_not_stop_the_rest()
    {
        int examId = await CreateExamAsync("TOPLU3"), otherId = await CreateExamAsync("TOPLU4");

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(examId, "Upload", [], ("file", "bozuk.pdf", "%PDF-1.7 bozuk dosya"u8.ToArray()))).Status);
        Assert.Contains("görüntü değil", Text((await UploadAsync(examId, "not.jpg", "bu bir resim degil"u8.ToArray()))[0], "error"));

        // Başka sınavın formu kaydedilmez; görüntüsü de saklanmaz ama kullanıcı sayfaya bakabilir
        var scans = Path.Combine(factory.TempDir, "scans", $"{examId}");
        var foreign = (await UploadAsync(examId, "yanlis.jpg", OmrEngineTests.Photo(new FormFill(Key, "5001"), examId: otherId)))[0];
        var row = await ReadAsync(examId, foreign);
        Assert.Equal("failed", Text(row, "status"));
        Assert.Contains("başka", Text(row, "message"));
        Assert.True(!Directory.Exists(scans) || Directory.GetFiles(scans).Length == 0);
        Assert.Equal(HttpStatusCode.OK, (await (await TeacherAsync()).GetAsync(Text(row, "imageUrl"))).StatusCode);

        // Bir sınavın bekleyen sayfasına başka sınav üzerinden erişilemez; yol içeren anahtar kabul edilmez
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(otherId, "Read", new() { ["tokens"] = Text(foreign, "token")! })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await (await TeacherAsync()).GetAsync($"/BulkScan/Page/{examId}?token=..%2F..%2Ftest")).StatusCode);

        // Kesinleşen sınava kâğıt eklenemez
        await UseAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Exams.Where(e => e.Id == examId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExamStatus.Kesinlesti)));
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(examId, "Read", new() { ["tokens"] = Text(foreign, "token")! })).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await (await TeacherAsync()).GetAsync($"/BulkScan/Index/{examId}")).StatusCode);

        // Öğrenci okutamaz
        var viewer = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await PostAsync(viewer, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = "ogrenci", ["Password"] = factory.PasswordOf("ogrenci") });
        Assert.Contains("AccessDenied", (await viewer.GetAsync($"/BulkScan/Index/{otherId}")).Headers.Location!.ToString());
    }

    [Fact]
    public async Task Pages_of_own_exam_papers_are_grouped_by_copy()
    {
        var examId = await CreateExamAsync("TOPLU5", type: SheetType.SerbestKagit);
        IReadOnlyList<OptionBox> boxes = [];
        byte[] Sheet(int copy, int page, params (int Q, char L)[] marks)
        {
            var draw = marks.Select(m => (boxes.Single(b => b.QuestionIndex == m.Q && b.Letter == m.L), "circle"));
            using var bmp = FreeformTestExam.RenderSheet(page, new SheetQr(SheetQr.FreeformPage, examId, copy, page, 2), null, draw);
            return PhotoSim.Photograph(bmp, rotateDegrees: copy == 0 ? 2 : -4, scale: 0.95f);
        }

        await UseAsync(async sp =>
        {
            var exam = await sp.GetRequiredService<ApplicationDbContext>().Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId);
            exam.Status = ExamStatus.Taslak;
            var (freeform, processing) = (sp.GetRequiredService<FreeformService>(), sp.GetRequiredService<ExamProcessingService>());
            static UploadedFile File(byte[] b) => new("dosya", b);
            Assert.True((await freeform.UploadPdfAsync(exam, File(FreeformTestExam.CreatePdf()))).Succeeded);
            await freeform.BuildStampedPdfAsync(exam, 0, "5001;Ali Ak\n5002;Banu Boz");
            Assert.True((await processing.CompleteDefinitionAsync(exam)).Succeeded);
            boxes = [.. FreeformService.MapOf(exam)!.ToOptionBoxes()];
            await freeform.ScanBlankAsync(exam, [File(Sheet(0, 1)), File(Sheet(0, 2))]);
            Assert.True((await processing.ScanAnswerKeyAsync(exam, "BBCCBC", ScanSource.ManuelGiris, null, null)).Succeeded);
            return Assert.IsType<OperationResult>(await processing.ApproveAnswerKeyAsync(exam, null)).Succeeded;
        });

        // Sayfalar karışık sırada yüklenir; ikinci öğrencinin 2. sayfası eksik
        var tokens = new Dictionary<int, List<string>>();
        foreach (var sheet in new[] { Sheet(1, 2, (4, 'B'), (5, 'C')), Sheet(2, 1, (0, 'B')), Sheet(1, 1, (0, 'B'), (1, 'A'), (2, 'C'), (3, 'C')) })
        {
            var token = Text((await UploadAsync(examId, "sayfa.jpg", sheet))[0], "token")!;
            var (_, page) = await SendAsync(examId, "Identify", new() { ["token"] = token });
            var copy = page.GetProperty("copyNo").GetInt32();
            if (!tokens.TryGetValue(copy, out var list)) tokens[copy] = list = [];
            list.Add(token);
        }
        Assert.Equal([2, 1], new[] { 1, 2 }.Select(c => tokens[c].Count));

        var http = await TeacherAsync();
        async Task<JsonElement> ReadCopyAsync(int copy)
        {
            var html = await http.GetStringAsync("/Exams/Create");
            var form = new MultipartFormDataContent { { new StringContent(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value), "__RequestVerificationToken" } };
            foreach (var token in tokens[copy]) form.Add(new StringContent(token), "tokens"); // aynı adla birden çok alan
            return JsonDocument.Parse(await (await http.PostAsync($"/BulkScan/Read/{examId}", form)).Content.ReadAsStringAsync()).RootElement;
        }
        var ali = await ReadCopyAsync(1);
        Assert.Equal(("ok", "5001", "5 D / 1 Y / 0 B"), (Text(ali, "status"), Text(ali, "studentNumber"), Text(ali, "result")));
        var banu = await ReadCopyAsync(2);
        Assert.Equal("failed", Text(banu, "status"));
        Assert.Contains("Eksik sayfa: 2", Text(banu, "message"));
    }

    [Theory]
    [InlineData(ForeignForms.Kind.Pink)]
    [InlineData(ForeignForms.Kind.Black)]
    public void Empty_forms_are_not_taken_for_blank_pages(ForeignForms.Kind kind)
    {
        using var form = ForeignForms.Render(kind);
        Assert.False(ImageTools.IsBlankPage(Encode(form, SKEncodedImageFormat.Jpeg)));
    }
}
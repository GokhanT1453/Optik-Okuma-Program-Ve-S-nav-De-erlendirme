using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.DAL;
using OptikSinav.BLL;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>Android uygulamasının siteyle birlikte çalışması: menü, uygulama içindeki site sayfaları, çerçeve bilgisi, dosyalar.</summary>
public class PhoneAppTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<OptikSinavApiClient> LoginAsync(string user)
    {
        var api = factory.NewClient();
        await api.LoginAsync(user, factory.PasswordOf(user));
        return api;
    }

    /// <summary>Uygulamanın gömülü tarayıcısı: site oturumunun çerezleri ve uygulamanın tarayıcı kimliği.</summary>
    private HttpClient Browser(IEnumerable<string> setCookies, bool inApp = true)
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        http.DefaultRequestHeaders.Add("Cookie", string.Join("; ", setCookies.Select(c => c.Split(';')[0])));
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Linux; Android 14) Chrome/120" + (inApp ? " " + AppBrowser.UserAgentMark + "1.2" : ""));
        return http;
    }

    private async Task<int> AddExamAsync(SheetType type, ExamStatus status)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var course = await db.Courses.FirstAsync(c => c.Code == "BIL101");
        var exam = new Exam { CourseId = course.Id, CreatedById = db.TeacherId(), Title = "Uygulama " + Guid.NewGuid().ToString("N")[..6], ExamDate = DateTime.Today, SheetType = type, Status = status };
        db.Exams.Add(exam);
        await db.SaveChangesAsync();
        return exam.Id;
    }

    [Theory]
    [InlineData("yonetici", false, false, false, true, true)] // yönetici: panel, kullanıcılar, dersler ve kayıtlar
    [InlineData("ogretmen", true, true, true, false, false)]
    [InlineData("kontrol", true, true, false, false, false)]
    [InlineData("ogrenci", false, false, false, false, false, true)]
    public async Task Menu_shows_only_what_the_role_may_open(string user, bool exams, bool reports, bool manage, bool users, bool logs, bool student = false)
    {
        var api = await LoginAsync(user);
        Assert.Equal(new AppMenu(exams, reports, manage, users, logs, Courses: !student, OwnResults: student), (await api.GetMeAsync()).Menu);

        // Menünün söylediği, sitenin izin verdiğiyle aynı olmalı
        var browser = Browser(await api.OpenWebSessionAsync());
        foreach (var (path, allowed) in new[] { ("/", !student), ("/MyResults", student), ("/Courses", !student), ("/Exams/Review", exams), ("/Reports", reports), ("/Exams/Create", manage), ("/Templates", manage), ("/Users", users), ("/AuditLogs", logs) })
        {
            var response = await browser.GetAsync(path);
            Assert.True(allowed == (response.StatusCode == HttpStatusCode.OK), $"{user} {path}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task Site_pages_open_in_the_app_without_a_second_login_or_menu()
    {
        var cookies = await (await LoginAsync("ogretmen")).OpenWebSessionAsync();

        var inApp = await Browser(cookies).GetStringAsync("/");
        Assert.Contains("in-phone-app", inApp);
        Assert.DoesNotContain("id=\"mainNav\"", inApp); // uygulamanın kendi alt menüsü var
        Assert.Contains("Hoş geldiniz", WebUtility.HtmlDecode(inApp));

        var inBrowser = await Browser(cookies, inApp: false).GetStringAsync("/");
        Assert.DoesNotContain("in-phone-app", inBrowser);
        Assert.Contains("id=\"mainNav\"", inBrowser);
    }

    [Fact]
    public async Task Site_session_needs_a_valid_token()
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("api/auth/web-session", null)).StatusCode);

        // Şifresi değişen kullanıcının eski token'ı site oturumu açamaz
        string token;
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var login = await http.PostAsJsonAsync("api/auth/login", new LoginRequest("kontrol", factory.PasswordOf("kontrol")));
            token = (await login.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
            async Task<HttpStatusCode> OpenAsync()
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/web-session");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return (await http.SendAsync(request)).StatusCode;
            }
            Assert.Equal(HttpStatusCode.NoContent, await OpenAsync());
            await users.UpdateSecurityStampAsync((await users.FindByNameAsync("kontrol"))!);
            Assert.Equal(HttpStatusCode.Unauthorized, await OpenAsync());
        }
    }

    [Fact]
    public async Task Drafts_are_listed_only_when_asked_and_the_frame_is_sent()
    {
        var draft = await AddExamAsync(SheetType.OptikForm, ExamStatus.Taslak);
        var optic = await AddExamAsync(SheetType.OptikForm, ExamStatus.AnahtarBekleniyor);
        var api = await LoginAsync("ogretmen");

        Assert.DoesNotContain(await api.GetExamsAsync(), e => e.Id == draft); // eski uygulama taslakları göstermez
        Assert.True((await api.GetExamsAsync(includeDrafts: true)).Single(e => e.Id == draft).IsDraft);

        var frame = (await api.GetExamAsync(optic)).Camera!;
        Assert.Equal((210, 297, 1, false), (frame.Width, frame.Height, frame.Pages, frame.CanTurn));
        Assert.Equal(4, frame.Marks.Count);
    }

    [Fact]
    public async Task Pdf_made_by_a_form_is_downloaded_from_its_own_address()
    {
        var examId = await AddExamAsync(SheetType.SerbestKagit, ExamStatus.Taslak);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pdf = FreeformTestExam.CreatePdf();
            var file = new UploadedFile("sinav.pdf", pdf);
            var exam = await db.Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId);
            Assert.Equal(ResultKind.Success, (await scope.ServiceProvider.GetRequiredService<BLL.Freeform.FreeformService>().UploadPdfAsync(exam, file)).Kind);
        }

        var teacher = await (await LoginAsync("ogretmen")).OpenWebSessionAsync();
        async Task<HttpResponseMessage> StampAsync(bool inApp)
        {
            var browser = Browser(teacher, inApp);
            var page = await browser.GetAsync($"/Exams/Details/{examId}");
            var html = await page.Content.ReadAsStringAsync();
            var antiforgery = page.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/Exams/StampedPdf/{examId}")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["copies"] = "2",
                    ["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value
                })
            };
            request.Headers.Add("Cookie", string.Join("; ", teacher.Select(c => c.Split(';')[0]).Concat(antiforgery)));
            browser.DefaultRequestHeaders.Remove("Cookie");
            return await browser.SendAsync(request);
        }

        // Tarayıcıda dosya doğrudan gelir; uygulamada kendi adresine yönlendirilir
        Assert.Equal("application/pdf", (await StampAsync(inApp: false)).Content.Headers.ContentType?.MediaType);
        var redirect = await StampAsync(inApp: true);
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        var address = redirect.Headers.Location!.ToString();
        Assert.StartsWith("/Exams/PhoneFile?key=", address);

        // Önce gömülü tarayıcı, sonra uygulama aynı adresi açar
        for (var i = 0; i < 2; i++)
        {
            var file = await Browser(teacher).GetAsync(address);
            Assert.Equal("application/pdf", file.Content.Headers.ContentType?.MediaType);
            Assert.EndsWith(".pdf", file.Content.Headers.ContentDisposition?.FileNameStar);
        }

        // Başka kullanıcı ve uydurma anahtar dosyayı alamaz
        var other = await (await LoginAsync("kontrol")).OpenWebSessionAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await Browser(other).GetAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Browser(teacher).GetAsync("/Exams/PhoneFile?key=yok")).StatusCode);
    }
}

/// <summary>Uygulamanın kamera ekranı fotoğrafı çerçeveye göre kırpar (ImageTools.CropToFrame).</summary>
public class FrameCropTests
{
    private const int ViewWidth = 1800, ViewHeight = 2400; // ekrandaki kamera görüntüsü 3:4

    /// <summary>Kâğıdı ekrandaki görüntünün ortasına, çerçevenin içine koyar.</summary>
    private static (SKBitmap Photo, ViewArea Area) Scene(SKBitmap page, bool sideways, float tilt = 1.5f)
    {
        float pageW = sideways ? page.Height : page.Width, pageH = sideways ? page.Width : page.Height;
        var fit = Math.Min(ViewWidth * .86f / pageW, ViewHeight * .86f / pageH);
        float w = pageW * fit, h = pageH * fit, pad = .08f * Math.Max(w, h);

        var photo = new SKBitmap(ViewWidth, ViewHeight);
        using var canvas = new SKCanvas(photo);
        using var image = SKImage.FromBitmap(page);
        canvas.Clear(new SKColor(120, 104, 88));
        canvas.Translate(ViewWidth / 2f, ViewHeight / 2f);
        canvas.RotateDegrees((sideways ? 90 : 0) + tilt);
        var (dw, dh) = (page.Width * fit * .97f, page.Height * fit * .97f);
        canvas.DrawImage(image, new SKRect(-dw / 2, -dh / 2, dw / 2, dh / 2), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return (photo, new ViewArea((ViewWidth / 2f - w / 2 - pad) / ViewWidth, (ViewHeight / 2f - h / 2 - pad) / ViewHeight, (w + 2 * pad) / ViewWidth, (h + 2 * pad) / ViewHeight));
    }

    /// <summary>Telefonun yaptığı gibi pikselleri yan kaydedip doğru yönü EXIF'e yazar.</summary>
    private static byte[] Encode(SKBitmap upright, int orientation)
    {
        var degrees = orientation switch { 3 => 180, 6 => -90, 8 => 90, _ => 0 };
        var swapped = orientation is 6 or 8;
        using var raw = new SKBitmap(swapped ? upright.Height : upright.Width, swapped ? upright.Width : upright.Height);
        using (var canvas = new SKCanvas(raw))
        {
            canvas.Translate(raw.Width / 2f, raw.Height / 2f);
            canvas.RotateDegrees(degrees);
            canvas.DrawBitmap(upright, -upright.Width / 2f, -upright.Height / 2f);
        }
        using var image = SKImage.FromBitmap(raw);
        var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 92).ToArray();
        byte[] exif =
        [
            0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0
        ];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)] // telefonların çoğu dik tutulunca
    [InlineData(8)]
    public void Upright_sheet_is_readable_whatever_way_the_phone_stores_it(int orientation)
    {
        const string key = "BDACEABDCECABEDDEBACABCDEEDCBABADCECEABDACEBDCAEDBECADEBACDE";
        using var form = FormRenderer.RenderBitmap(new FormHeader("BIL101", "Vize"), 5, new FormFill(key, "2026014"), dpi: 200);
        var (photo, area) = Scene(form, sideways: false);
        using (photo)
        {
            var cropped = ImageTools.CropToFrame(Encode(photo, orientation), ViewWidth / (double)ViewHeight, area);
            using var result = SKBitmap.Decode(cropped);
            Assert.True(result.Height > result.Width);
            Assert.True(result.Height < ViewHeight); // çevredeki zemin atıldı
            var read = OmrEngine.Read(cropped);
            Assert.Equal((key, "2026014"), (read.AnswersFor(60), read.StudentNumber));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void Wide_sheet_shown_sideways_is_turned_upright(int orientation)
    {
        // Yatay kâğıt; sol üst köşesi kırmızı, sağ üst köşesi mavi
        using var page = new SKBitmap(1414, 1000);
        using (var canvas = new SKCanvas(page))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(0, 0, 300, 300, new SKPaint { Color = SKColors.Red });
            canvas.DrawRect(1114, 0, 300, 300, new SKPaint { Color = SKColors.Blue });
        }
        var (photo, area) = Scene(page, sideways: true, tilt: 0);
        using (photo)
        {
            using var result = SKBitmap.Decode(ImageTools.CropToFrame(Encode(photo, orientation), ViewWidth / (double)ViewHeight, area, paperTopAtRight: true));
            Assert.True(result.Width > result.Height);
            SKColor At(double x, double y) => result.GetPixel((int)(x * result.Width), (int)(y * result.Height));
            Assert.True(At(.18, .2) is { Red: > 200, Blue: < 80 }, At(.18, .2).ToString());
            Assert.True(At(.82, .2) is { Blue: > 200, Red: < 80 }, At(.82, .2).ToString());
            Assert.True(At(.5, .8) is { Red: > 200, Green: > 200, Blue: > 200 }, At(.5, .8).ToString());
        }
    }

    [Fact]
    public void Photo_with_other_proportions_is_cut_like_the_screen_shows_it()
    {
        // Ekranda 3:4 görünür, fotoğraf 9:16: üstten ve alttan eşit miktarda görünmeyen bölüm vardır
        using var photo = new SKBitmap(900, 1600);
        using (var canvas = new SKCanvas(photo))
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawRect(0, 200, 900, 1200, new SKPaint { Color = SKColors.White });
        }
        using var result = SKBitmap.Decode(ImageTools.CropToFrame(Encode(photo, 1), 3 / 4.0, new ViewArea(-.1, -.1, 1.2, 1.2)));
        Assert.Equal(900, result.Width);
        Assert.InRange(result.Height, 1430, 1450); // 1200 × 1,2, fotoğrafın dışına taşmadan

        using var frame = SKBitmap.Decode(ImageTools.CropToFrame(Encode(photo, 1), 3 / 4.0, new ViewArea(0, 0, 1, 1)));
        Assert.Equal((900, 1200), (frame.Width, frame.Height));
        Assert.True(frame.GetPixel(450, 10).Red > 200 && frame.GetPixel(450, 1190).Red > 200);
    }
}

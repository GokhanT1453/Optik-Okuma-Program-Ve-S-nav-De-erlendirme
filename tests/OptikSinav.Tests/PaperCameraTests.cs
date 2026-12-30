using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.Omr.Templates;
using OptikSinav.DAL;
using OptikSinav.BLL;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>Telefondaki çerçeveli kamera: çerçevenin ayarları, sayfadaki yeri ve çektiği görüntünün okunabilirliği.</summary>
public class PaperCameraTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static Exam NewExam(SheetType type, FormTemplate? template = null) => new() { Title = "Deneme", SheetType = type, FormTemplate = template };

    [Fact]
    public void Frame_has_the_proportions_and_corner_marks_of_the_sheet()
    {
        var optic = PaperCamera.For(NewExam(SheetType.OptikForm), "scanFile", 1);
        Assert.Equal((210, 297, 1, false), (optic.Width, optic.Height, optic.Pages, optic.CanTurn));
        Assert.Equal(4, optic.Marks.Count);
        Assert.Equal(new CameraMark(0.0476, 0.0337, 0.0381, 0.0269), optic.Marks[0]); // sol üst: 10 mm içeride, 8 mm kare

        var free = PaperCamera.For(NewExam(SheetType.SerbestKagit), "scanFile", 3);
        Assert.Equal(3, free.Pages);
        Assert.Contains("QR", free.Tip);

        // Yatay kayıtlı şablon, kâğıt kenarından hizalanıyor: çerçeve yatay, köşe karesi yok
        var wide = new OmrTemplate { Width = 1000, Height = 707, Anchor = AnchorMode.PaperCorners };
        var saved = PaperCamera.For(NewExam(SheetType.KayitliSablon, new FormTemplate { Name = "Yatay", ImagePath = "x.jpg", TemplateJson = wide.ToJson() }), "scanFile", 1);
        Assert.Equal((1000, 707), (saved.Width, saved.Height));
        Assert.Empty(saved.Marks);
        Assert.Contains("dört kenarı", saved.Tip);

        // Şablon bulunamazsa veya form yeniyse yönü kullanıcı seçer
        Assert.True(PaperCamera.For(NewExam(SheetType.KayitliSablon), "scanFile", 1).CanTurn);
        Assert.True(PaperCamera.Unknown("photo").CanTurn);
    }

    /// <summary>
    /// paper-camera.js çerçeveyi ve çevresinden %8 payı kırpar. Telefonun kamerası düşük çözünürlük verse bile (kâğıdın kısa
    /// kenarı 780 piksel) ve telefon yan tutulsa da kâğıt okunabilmeli.
    /// </summary>
    [Theory]
    [InlineData(1450, 0)]
    [InlineData(1450, 1)]
    [InlineData(1450, 3)]
    [InlineData(780, 0)]
    [InlineData(780, 1)]
    public void Photo_cropped_to_the_frame_is_readable(int shortSide, int quarterTurns)
    {
        const string key = "BDACEABDCECABEDDEBACABCDEEDCBABADCECEABDACEBDCAEDBECADEBACDE"; // 60 soru
        using (var form = FormRenderer.RenderBitmap(new FormHeader("BIL101", "Vize"), 5, new FormFill(key, "2026014"), dpi: 200))
        {
            var read = OmrEngine.Read(FramedPhoto(form, shortSide, quarterTurns));
            Assert.Equal((key, "2026014"), (read.AnswersFor(60), read.StudentNumber));
        }

        const string answers = "ABCDEEDCBAABCDEABCDEAEDCBCCCCCDDDDDAEBECDABBADEECA";
        OmrTemplate template;
        byte[] blankImage;
        using (var blank = ForeignForms.Render(ForeignForms.Kind.Pink, dpi: 200))
        {
            var built = TemplateBuilder.CreateFromBlank(FramedPhoto(blank, 1450, 0));
            ForeignForms.DefineRegions(built.Template, ForeignForms.Kind.Pink);
            TemplateBuilder.Prepare(built.Template, built.CanonicalJpeg);
            (template, blankImage) = (built.Template, built.CanonicalJpeg);
        }
        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, answers, "20260417", dpi: 200);
        var result = TemplateReader.Read(template, FramedPhoto(filled, shortSide, quarterTurns), blankImage);
        Assert.Equal((answers, "20260417"), (result.Answers, result.StudentNumber));
    }

    private static byte[] FramedPhoto(SKBitmap page, int shortSide, int quarterTurns)
    {
        var (w, h) = (shortSide, shortSide * page.Height / page.Width);
        var pad = .08f * h;
        var (fullW, fullH) = ((int)(w + 2 * pad), (int)(h + 2 * pad));
        var sideways = quarterTurns % 2 == 1;
        using var photo = new SKBitmap(sideways ? fullH : fullW, sideways ? fullW : fullH);
        using (var canvas = new SKCanvas(photo))
        using (var image = SKImage.FromBitmap(page))
        {
            canvas.Clear(new SKColor(120, 104, 88));
            canvas.Translate(photo.Width / 2f, photo.Height / 2f);
            canvas.RotateDegrees(quarterTurns * 90 + 1.5f); // el titremesi kadar eğik
            canvas.DrawImage(image, new SKRect(-w / 2f * .97f, -h / 2f * .97f, w / 2f * .97f, h / 2f * .97f), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var final = SKImage.FromBitmap(photo);
        return final.Encode(SKEncodedImageFormat.Jpeg, 88).ToArray();
    }

    [Fact]
    public async Task Every_page_that_takes_a_photo_offers_the_framed_camera()
    {
        int optic, free;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var course = await db.Courses.FirstAsync(c => c.Code == "BIL101");
            Exam Add(SheetType type, ExamStatus status) => db.Exams.Add(new Exam
            {
                CourseId = course.Id, CreatedById = db.TeacherId(), Title = "Kamera " + type, ExamDate = DateTime.Today, SheetType = type, Status = status, QuestionCount = 20
            }).Entity;
            var a = Add(SheetType.OptikForm, ExamStatus.AnahtarBekleniyor);
            var b = Add(SheetType.KayitliSablon, ExamStatus.AnahtarBekleniyor); // şablonu silinmiş eski kayıt: sayfa yine açılmalı
            await db.SaveChangesAsync();
            (optic, free) = (a.Id, b.Id);
        }

        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(http, factory.PasswordOf("ogretmen"));
        foreach (var (url, inputId) in new[] { ($"/Exams/ScanKey/{optic}", "scanFile"), ($"/Exams/ScanKey/{free}", "scanFile"), ("/Templates/Create", "photo") })
        {
            var html = WebUtility.HtmlDecode(await http.GetStringAsync(url));
            var settings = JsonDocument.Parse(Regex.Match(html, "data-paper-camera=\"(\\{.*?\\})\"", RegexOptions.Singleline).Groups[1].Value).RootElement;
            Assert.Equal(inputId, settings.GetProperty("inputId").GetString());
            Assert.Contains($"id=\"{inputId}\"", html);
            foreach (var file in new[] { "css/paper-camera", "js/paper-camera" })
            {
                var asset = Regex.Match(html, $"(?:href|src)=\"(/{file}[^\"]+)\"").Groups[1].Value;
                Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(asset)).StatusCode);
            }
        }
    }

    internal static async Task LoginAsync(HttpClient http, string password)
    {
        var html = await http.GetStringAsync("/Account/Login");
        var response = await http.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value,
            ["UserNameOrEmail"] = "ogretmen", ["Password"] = password
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }
}

/// <summary>Telefonun canlı kamerayı açabilmesi için sunucunun http yanında açtığı https kapısı (gerçek ağ bağlantısıyla).</summary>
public class PhoneCameraHttpsTests
{
    [Fact]
    public async Task Site_opens_on_both_addresses_and_the_session_is_shared()
    {
        await using var app = new ApiFactory();
        // Kapı doluysa sıradaki boş kapıya geçer
        using var busy = HoldPort(20000);
        int httpsPort = ((IPEndPoint)busy.LocalEndpoint).Port, httpPort = FreePort(26000);
        var certificateFile = Path.Combine(app.TempDir, "https", "telefon.pfx");
        await using var server = app.WithWebHostBuilder(b =>
        {
            b.UseSetting(WebHostDefaults.ServerUrlsKey, $"http://127.0.0.1:{httpPort}");
            b.UseSetting("PhoneCamera:HttpsPort", httpsPort.ToString());
            b.UseSetting("PhoneCamera:CertificatePath", certificateFile);
        });
        server.UseKestrel();
        server.StartServer();

        var opened = server.Services.GetRequiredService<PhoneCameraAddress>().HttpsPort!.Value;
        Assert.InRange(opened, httpsPort + 1, httpsPort + 49);
        using var expected = PhoneCameraHttps.LoadOrCreate(certificateFile);
        var cookies = new CookieContainer();
        HttpClient Browser(string address) => new(new HttpClientHandler
        {
            AllowAutoRedirect = false, CookieContainer = cookies,
            ServerCertificateCustomValidationCallback = (_, shown, _, _) => shown!.Thumbprint == expected.Thumbprint
        }) { BaseAddress = new Uri(address) };
        using var secure = Browser($"https://localhost:{opened}");
        using var plain = Browser($"http://localhost:{httpPort}");

        // http adresi https'e yönlendirilmez: eskisi gibi açılır
        Assert.Equal(HttpStatusCode.OK, (await plain.GetAsync("/Account/Login")).StatusCode);

        // https'te açılan oturum http'de de geçerlidir ve http'de yenilenebilir (çerezler "yalnızca https" değildir)
        await PaperCameraTests.LoginAsync(secure, app.PasswordOf("ogretmen"));
        Assert.Equal(HttpStatusCode.OK, (await secure.GetAsync("/Templates/Create")).StatusCode);
        var page = await plain.GetAsync("/Templates/Create");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains($"data-https-port=\"{opened}\"", await page.Content.ReadAsStringAsync());
        Assert.NotEmpty(cookies.GetAllCookies());
        Assert.DoesNotContain(cookies.GetAllCookies(), c => c.Secure);
    }

    [Fact]
    public async Task Without_the_setting_no_extra_port_is_opened()
    {
        await using var app = new ApiFactory();
        Assert.Null(app.Services.GetRequiredService<PhoneCameraAddress>().HttpsPort);
    }

    [Fact]
    public void Certificate_is_kept_between_starts_and_replaced_when_broken()
    {
        var folder = Path.Combine(Path.GetTempPath(), "optiksinav-cert-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, "telefon.pfx");
        try
        {
            using var first = PhoneCameraHttps.LoadOrCreate(file);
            using var again = PhoneCameraHttps.LoadOrCreate(file);
            Assert.Equal(first.Thumbprint, again.Thumbprint);
            Assert.True(first.HasPrivateKey);
            Assert.InRange((first.NotAfter - first.NotBefore).TotalDays, 700, 825);
            var names = first.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
            Assert.Contains("localhost", names.EnumerateDnsNames());
            Assert.Contains(Dns.GetHostName() + ".local", names.EnumerateDnsNames(), StringComparer.OrdinalIgnoreCase);

            File.WriteAllText(file, "bozuk");
            using var renewed = PhoneCameraHttps.LoadOrCreate(file);
            Assert.NotEqual(first.Thumbprint, renewed.Thumbprint);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static int FreePort(int from)
    {
        using var probe = HoldPort(from);
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    /// <summary>
    /// Verilen sayıdan başlayan 4000 kapıdan boş birini tutar. Kapı 0 istenseydi Windows, giden bağlantılara da dağıttığı 49152 ve üstünden
    /// verirdi; sunucu açılana kadar o kapıyı veya komşusunu aynı anda çalışan başka bir test kapabilirdi.
    /// </summary>
    private static TcpListener HoldPort(int from)
    {
        while (true)
        {
            var listener = new TcpListener(IPAddress.Loopback, Random.Shared.Next(from, from + 4000));
            try
            {
                listener.Start();
                return listener;
            }
            catch (SocketException)
            {
                listener.Dispose(); // dolu: başka bir kapı dene
            }
        }
    }
}

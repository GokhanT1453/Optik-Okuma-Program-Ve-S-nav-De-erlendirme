using System.Collections.Immutable;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.DAL;
using OptikSinav.UI.Hosting;

namespace OptikSinav.Tests;

/// <summary>Gerçek uygulamayı geçici bir SQLite veritabanı ve geçici görüntü klasörüyle başlatır.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    /// <summary>appsettings.Development.json'daki dört demo hesabın şifreleri. Depoda yazmaz, her çalıştırmada yeniden üretilir.</summary>
    private static readonly string[] DemoPasswords = [Secrets.New(), Secrets.New(), Secrets.New(), Secrets.New()];

    static ApiFactory()
    {
        foreach (var password in DemoPasswords)
            ImmutableInterlocked.Update(ref InternetTunnel.DemoPasswords, (known, hash) => known.Add(hash), InternetTunnel.HashOf(password));
    }

    public string TempDir { get; } = Path.Combine(Path.GetTempPath(), "optiksinav-tests-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(TempDir);
        builder.UseEnvironment("Development"); // migration + demo kullanıcılar
        builder.UseSetting("ConnectionStrings:Sqlite", $"Data Source={Path.Combine(TempDir, "test.db")};Pooling=False");
        builder.UseSetting("ScanStorage:Path", Path.Combine(TempDir, "scans"));
        builder.UseSetting("TemplateStorage:Path", Path.Combine(TempDir, "templates"));
        builder.UseSetting("FormTemplateStorage:Path", Path.Combine(TempDir, "form-templates"));
        builder.UseSetting("AndroidApp:Path", Path.Combine(TempDir, "android"));
        for (var i = 0; i < DemoPasswords.Length; i++) builder.UseSetting($"SeedUsers:{i}:Password", DemoPasswords[i]);
    }

    public string PasswordOf(string userName) =>
        Services.GetRequiredService<IConfiguration>().GetSection("SeedUsers").GetChildren()
            .First(s => s["UserName"] == userName)["Password"]!;

    public OptikSinavApiClient NewClient() => new(CreateClient(), new InMemoryTokenStore());

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(TempDir, recursive: true); } catch (IOException) { }
    }
}

/// <summary>
/// Mobil uygulamanın akışı uçtan uca: telefonun yapacağı gibi fotoğraf OMR ile okunur, sonuç API'ye gönderilir.
/// (Kamera ve OCR yerine sentetik fotoğraf ve "OCR sonucu" kullanılır.)
/// </summary>
public class MobileApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Key = "BDACEABDCECABEDDEBAC"; // 20 soru

    private async Task<int> CreateExamAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var course = await db.Courses.FirstAsync(c => c.Code == "BIL101");
        var exam = new Exam
        {
            CourseId = course.Id, CreatedById = db.TeacherId(), Title = "API Test " + Guid.NewGuid().ToString("N")[..6], ExamDate = DateTime.Today,
            Status = ExamStatus.AnahtarBekleniyor
        };
        db.Exams.Add(exam);
        if (!await db.Students.AnyAsync(s => s.StudentNumber == "2026003"))
            db.Students.Add(new Student { StudentNumber = "2026003", FullName = "Kayıtlı Öğrenci", InstitutionId = course.InstitutionId });
        await db.SaveChangesAsync();
        return exam.Id;
    }

    [Fact]
    public async Task Full_mobile_scanning_flow()
    {
        var examId = await CreateExamAsync();
        var api = factory.NewClient();
        await api.LoginAsync("ogretmen", factory.PasswordOf("ogretmen"));

        var me = await api.GetMeAsync();
        Assert.True(me.CanApprove);

        var exams = await api.GetExamsAsync();
        Assert.Contains(exams, e => e.Id == examId);
        var detail = await api.GetExamAsync(examId);
        Assert.Contains(ExamActions.ScanKey, detail.AllowedActions);
        Assert.DoesNotContain(ExamActions.ScanPaper, detail.AllowedActions);

        // 1) Cevap anahtarı: fotoğraf → cihazda OMR → API
        var keyPhoto = OmrEngineTests.Photo(new FormFill(Key), rotateDegrees: 3);
        var keyRead = OmrEngine.Read(keyPhoto);
        var keyResult = await api.SubmitAnswerKeyAsync(examId, keyRead.KeyAnswers, keyRead.Confidence, keyPhoto);
        Assert.Equal("Success", keyResult.Kind);
        Assert.Contains("20 soru", keyResult.Message);

        // Anahtar onaylanmadan kâğıt reddedilir (sunucu tarafı kural)
        var early = await api.SubmitPaperAsync(examId, "2026001", "Ayşe Yılmaz", Key, 1, null);
        Assert.Equal("Error", early.Kind);

        Assert.Equal("Success", (await api.ApproveAnswerKeyAsync(examId)).Kind);

        // 2) Tam doğru kâğıt; ad OCR ile okunmuş
        var p1 = OmrEngineTests.Photo(new FormFill(Key, "2026001"), rotateDegrees: -5);
        var r1 = OmrEngine.Read(p1);
        var res1 = await api.SubmitPaperAsync(examId, r1.StudentNumber, "Ayşe Yılmaz", r1.AnswersFor(20), r1.Confidence, p1);
        Assert.Equal("Success", res1.Kind);
        Assert.Contains("puan 100", res1.Message);
        Assert.Equal("OkumaDevamEdiyor", res1.Status);

        // 3) OCR adı okuyamadı, numara sistemde yok → kontrol kuyruğu
        var p2 = OmrEngineTests.Photo(new FormFill("BDACEABDCECABEDDEB--", "2026002"));
        var r2 = OmrEngine.Read(p2);
        var res2 = await api.SubmitPaperAsync(examId, r2.StudentNumber, null, r2.AnswersFor(20), r2.Confidence, p2);
        Assert.Equal("Warning", res2.Kind);
        Assert.Contains("Ad-soyad okunamadı", res2.Message);

        // 4) OCR adı okuyamadı ama numara kayıtlı → ad kayıttan alınır, kâğıt puanlanır
        var p3 = OmrEngineTests.Photo(new FormFill(Key, "2026003"));
        var r3 = OmrEngine.Read(p3);
        var res3 = await api.SubmitPaperAsync(examId, r3.StudentNumber, null, r3.AnswersFor(20), r3.Confidence, p3);
        Assert.Equal("Success", res3.Kind);
        Assert.Contains("Kayıtlı Öğrenci", res3.Message);

        // Görüntüler saklandı ve ad-soyad kırpıntısı sunucuda üretildi
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var paths = await db.ScanRecords.Where(s => s.ExamId == examId).Select(s => s.ImagePath).ToListAsync();
            Assert.Equal(4, paths.Count(p => p is not null));
            foreach (var p in paths.Where(p => p is not null))
            {
                var full = Path.Combine(factory.TempDir, "scans", p!.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(full), full);
                Assert.True(File.Exists(full.Replace(".jpg", "_ad.png")));
            }
            Assert.True(await db.ScanRecords.AnyAsync(s => s.ExamId == examId && s.Source == ScanSource.MobilKamera));
        }

        var finish = await api.FinishReadingAsync(examId);
        Assert.Equal("Warning", finish.Kind); // 1 kâğıt kontrol bekliyor
        Assert.Equal("KontrolBekliyor", finish.Status);

        // Okuma bittikten sonra anahtar okutma kural ihlalidir (409)
        var late = await api.SubmitAnswerKeyAsync(examId, Key, null, null);
        Assert.Equal("Error", late.Kind);
    }

    [Fact]
    public async Task Freeform_exam_flow_through_api()
    {
        // Hazırlık (web panelinde yapılan adımlar): serbest kâğıtlı sınav, PDF yükleme, öğrenci listesiyle basım
        int examId;
        BLL.Freeform.FreeformMap map;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var freeform = scope.ServiceProvider.GetRequiredService<BLL.Freeform.FreeformService>();
            var processing = scope.ServiceProvider.GetRequiredService<BLL.ExamProcessingService>();

            var course = await db.Courses.FirstAsync(c => c.Code == "BIL101");
            var exam = new Exam { CourseId = course.Id, CreatedById = db.TeacherId(), Title = "Serbest " + Guid.NewGuid().ToString("N")[..6], ExamDate = DateTime.Today, SheetType = SheetType.SerbestKagit };
            db.Exams.Add(exam);
            await db.SaveChangesAsync();
            examId = exam.Id;

            var pdf = FreeformTestExam.CreatePdf();
            var file = new BLL.UploadedFile("sinav.pdf", pdf);
            Assert.Equal(BLL.ResultKind.Success, (await freeform.UploadPdfAsync(exam, file)).Kind);
            var (stamped, _) = await freeform.BuildStampedPdfAsync(exam, 0, "2026010;Deniz Arslan\n2026011;Can Yücel");
            Assert.True(stamped.Length > 1000);
            Assert.True((await processing.CompleteDefinitionAsync(exam)).Succeeded);
            map = BLL.Freeform.FreeformService.MapOf(exam)!;
        }

        var boxes = map.ToOptionBoxes();
        byte[] Sheet(int copy, int page, params (int Q, char L)[] marks)
        {
            var draw = marks.Select(m => (boxes.Single(b => b.QuestionIndex == m.Q && b.Letter == m.L), "circle"));
            using var bmp = FreeformTestExam.RenderSheet(page, new SheetQr(SheetQr.FreeformPage, examId, copy, page, 2), null, draw);
            return PhotoSim.Photograph(bmp, rotateDegrees: copy == 0 ? 2 : -4, scale: 0.95f);
        }

        var api = factory.NewClient();
        await api.LoginAsync("ogretmen", factory.PasswordOf("ogretmen"));

        var detail = await api.GetExamAsync(examId);
        Assert.True(detail.Exam.IsFreeform);
        Assert.Equal(2, detail.Exam.PageCount);
        Assert.Contains(ExamActions.ScanBlank, detail.AllowedActions);
        Assert.DoesNotContain(ExamActions.ScanKey, detail.AllowedActions); // boş kâğıt referansı yok

        // 1) Boş öğretmen kopyası
        var blank = await api.SubmitBlankPagesAsync(examId, [Sheet(0, 1), Sheet(0, 2)]);
        Assert.Equal("Success", blank.Kind);
        Assert.Contains(ExamActions.ScanKey, (await api.GetExamAsync(examId)).AllowedActions);

        // 2) Cevap anahtarı (öğretmen kopyası, doğru şıklar daire içinde)
        (int, char)[] key = [(0, 'B'), (1, 'B'), (2, 'C'), (3, 'C'), (4, 'B'), (5, 'C')];
        var keyRead = await api.ReadOnServerAsync(examId, true, [Sheet(0, 2, key), Sheet(0, 1, key)]); // sayfa sırası önemsiz
        Assert.Equal("BBCCBC", keyRead.Answers);
        Assert.Equal("Success", (await api.SubmitAnswerKeyAsync(examId, keyRead.Answers, keyRead.Confidence, null, imageIds: keyRead.ImageIds)).Kind);
        Assert.Equal("Success", (await api.ApproveAnswerKeyAsync(examId)).Kind);

        // 3) Öğrenci (kopya 1 = listedeki ilk öğrenci): kimlik QR koddan
        var read = await api.ReadOnServerAsync(examId, false, [Sheet(1, 1, (0, 'B'), (1, 'A'), (2, 'C'), (3, 'C')), Sheet(1, 2, (4, 'B'), (5, 'C'))]);
        Assert.True(read.FromRoster);
        Assert.Equal("2026010", read.StudentNumber);
        Assert.Equal("Deniz Arslan", read.StudentName);
        Assert.Equal("BACCBC", read.Answers);
        Assert.False(string.IsNullOrEmpty(read.NameImagePng));

        var saved = await api.SubmitPaperAsync(examId, read.StudentNumber, read.StudentName, read.Answers, read.Confidence, null, imageIds: read.ImageIds);
        Assert.Equal("Success", saved.Kind);
        Assert.Contains("5 D / 1 Y", saved.Message);

        // Sayfa görüntüleri kâğıda bağlandı (2 sayfa)
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(2, await db.ScanRecords.CountAsync(s => s.PaperId == saved.EntityId && s.ImagePath != null));
        }

        // 4) Hatalı kullanım: öğretmen kopyası öğrenci kâğıdı olarak, eksik sayfa
        var teacher = await Assert.ThrowsAsync<ApiException>(() => api.ReadOnServerAsync(examId, false, [Sheet(0, 1), Sheet(0, 2)]));
        Assert.Contains("öğretmen kopyası", teacher.Message);
        var missing = await Assert.ThrowsAsync<ApiException>(() => api.ReadOnServerAsync(examId, false, [Sheet(2, 1)]));
        Assert.Contains("Eksik sayfa", missing.Message);
    }

    [Fact]
    public async Task Template_exam_flow_through_api()
    {
        // Hazırlık (web panelinde yapılan adımlar): boş pembe yayınevi formundan şablon, alanlar, şablonlu sınav
        int examId, templateId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var templates = scope.ServiceProvider.GetRequiredService<BLL.Templates.TemplateService>();
            var processing = scope.ServiceProvider.GetRequiredService<BLL.ExamProcessingService>();

            using var blankForm = ForeignForms.Render(ForeignForms.Kind.Pink);
            var photo = PhotoSim.Photograph(blankForm, rotateDegrees: 2, scale: 0.92f);
            var entity = await templates.CreateAsync("Yayınevi denemesi", null,
                new BLL.UploadedFile("bos.jpg", photo), null);
            var definition = BLL.Templates.TemplateService.Definition(entity);
            ForeignForms.DefineRegions(definition, ForeignForms.Kind.Pink);
            var saved = await templates.SaveRegionsAsync(entity, definition.Regions);
            Assert.True(saved.Succeeded, saved.Message);
            Assert.Equal(50, entity.QuestionCount);
            templateId = entity.Id;

            var course = await db.Courses.FirstAsync(c => c.Code == "BIL101");
            var exam = new Exam
            {
                CourseId = course.Id, CreatedById = db.TeacherId(), Title = "Şablon " + Guid.NewGuid().ToString("N")[..6], ExamDate = DateTime.Today,
                SheetType = SheetType.KayitliSablon, FormTemplateId = entity.Id, OptionCount = entity.OptionCount
            };
            db.Exams.Add(exam);
            if (!await db.Students.AnyAsync(s => s.StudentNumber == "2026003"))
                db.Students.Add(new Student { StudentNumber = "2026003", FullName = "Kayıtlı Öğrenci", InstitutionId = course.InstitutionId });
            await db.SaveChangesAsync();
            Assert.True((await processing.CompleteDefinitionAsync(exam)).Succeeded);
            examId = exam.Id;
        }

        const string key = "ABCDEEDCBAABCDEBCDEAEDCBACCCCC"; // 30 soru (formda 50 var)
        byte[] Sheet(string answers, string? number = null, ForeignForms.Kind kind = ForeignForms.Kind.Pink)
        {
            using var bmp = ForeignForms.Render(kind, answers, number);
            return PhotoSim.Photograph(bmp, rotateDegrees: -4, scale: 0.9f);
        }

        var api = factory.NewClient();
        await api.LoginAsync("ogretmen", factory.PasswordOf("ogretmen"));

        var detail = await api.GetExamAsync(examId);
        Assert.True(detail.Exam.IsTemplate);
        Assert.True(detail.Exam.IsServerRead);
        Assert.Equal("Yayınevi denemesi", detail.Exam.TemplateName);
        Assert.Contains(ExamActions.ScanKey, detail.AllowedActions);
        Assert.DoesNotContain(ExamActions.ScanBlank, detail.AllowedActions);

        // 1) Cevap anahtarı: soru sayısı anahtardan (30)
        var keyRead = await api.ReadOnServerAsync(examId, true, [Sheet(key)]);
        Assert.Equal(key, keyRead.Answers);
        var keySaved = await api.SubmitAnswerKeyAsync(examId, keyRead.Answers, keyRead.Confidence, null, imageIds: keyRead.ImageIds);
        Assert.Equal("Success", keySaved.Kind);
        Assert.Contains("30 soru", keySaved.Message);
        Assert.Equal("Success", (await api.ApproveAnswerKeyAsync(examId)).Kind);

        // 2) Öğrenci: numara işaretlemeden, ad kayıttan
        var read = await api.ReadOnServerAsync(examId, false, [Sheet("ABCDEEDCBAABCDEBCDEAEDCBACCCC-", "2026003")]);
        Assert.Equal("2026003", read.StudentNumber);
        Assert.Equal("Kayıtlı Öğrenci", read.StudentName);
        Assert.True(read.FromRoster);
        Assert.Equal(30, read.Answers.Length);
        Assert.False(string.IsNullOrEmpty(read.NameImagePng));
        var saved2 = await api.SubmitPaperAsync(examId, read.StudentNumber, read.StudentName, read.Answers, read.Confidence, null, imageIds: read.ImageIds);
        Assert.Equal("Success", saved2.Kind);
        Assert.Contains("29 D / 0 Y", saved2.Message);

        // 3) Yanlış form (başka kurumun formu) reddedilir
        var wrong = await Assert.ThrowsAsync<ApiException>(() => api.ReadOnServerAsync(examId, false, [Sheet(key, "123456", ForeignForms.Kind.Black)]));
        Assert.Contains("şablon", wrong.Message);

        // 4) Okutulmuş sınavda kullanılan şablon artık değiştirilemez
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var templates = scope.ServiceProvider.GetRequiredService<BLL.Templates.TemplateService>();
            var entity = await db.FormTemplates.FirstAsync(t => t.Id == templateId);
            Assert.False((await templates.SaveRegionsAsync(entity, [])).Succeeded);
            Assert.False((await templates.DeleteAsync(entity)).Succeeded);
        }
    }

    [Fact]
    public async Task Template_saved_with_old_fitting_is_refitted_before_reading()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var templates = scope.ServiceProvider.GetRequiredService<BLL.Templates.TemplateService>();
        static BLL.UploadedFile File(byte[] jpeg) => new("form.jpg", jpeg);

        using var blankForm = ForeignForms.Render(ForeignForms.Kind.Pink);
        var entity = await templates.CreateAsync("Eski kayıt", null, File(PhotoSim.Photograph(blankForm, scale: 0.92f)), null);
        var definition = BLL.Templates.TemplateService.Definition(entity);
        ForeignForms.DefineRegions(definition, ForeignForms.Kind.Pink);
        Assert.True((await templates.SaveRegionsAsync(entity, definition.Regions)).Succeeded);

        // Eski sürümün kaydı: sürüm bilgisi yok, yuvarlaklar yerinden kaymış
        definition = BLL.Templates.TemplateService.Definition(entity);
        definition.FitVersion = 0;
        foreach (var b in definition.Regions.SelectMany(r => r.Bubbles)) b.X += 9;
        entity.TemplateJson = definition.ToJson();
        await db.SaveChangesAsync();

        const string answers = "ABCDEEDCBAABCDEBCDEAEDCBA";
        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, answers, "20260417");
        var result = await templates.TestAsync(entity, File(PhotoSim.Photograph(filled, rotateDegrees: 2, scale: 0.9f)));

        Assert.Equal(answers, result.KeyAnswers);
        Assert.Equal("20260417", result.StudentNumber);
        var stored = await db.FormTemplates.AsNoTracking().FirstAsync(t => t.Id == entity.Id);
        Assert.Equal(Omr.Templates.TemplateBuilder.CurrentFit, BLL.Templates.TemplateService.Definition(stored).FitVersion);
    }

    [Fact]
    public async Task Requests_without_token_are_rejected()
    {
        var ex = await Assert.ThrowsAsync<ApiException>(() => factory.NewClient().GetExamsAsync());
        Assert.True(ex.IsUnauthorized);
    }

    [Fact]
    public async Task Wrong_password_gets_generic_message()
    {
        var ex = await Assert.ThrowsAsync<ApiException>(() => factory.NewClient().LoginAsync("ogretmen", "yanlis-Sifre1"));
        Assert.Equal("Kullanıcı adı/e-posta veya şifre hatalı.", ex.Message);
    }

    [Fact]
    public async Task Student_cannot_scan()
    {
        var api = factory.NewClient();
        await api.LoginAsync("ogrenci", factory.PasswordOf("ogrenci"));
        var ex = await Assert.ThrowsAsync<ApiException>(() => api.GetExamsAsync());
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, ex.StatusCode);
    }

    [Fact]
    public async Task Api_has_no_public_register_endpoint()
    {
        // Yönlendirme takip edilmez: giriş sayfasına 302 ya da 404 dönmeli, asla başarılı yanıt değil.
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await http.PostAsync("api/auth/register", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        Assert.False(response.IsSuccessStatusCode, response.StatusCode.ToString());
    }
}

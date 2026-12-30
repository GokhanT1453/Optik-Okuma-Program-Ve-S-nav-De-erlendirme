using System.Net;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;
using OptikSinav.BLL;
using OptikSinav.BLL.Templates;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>Her öğretim elemanı yalnızca kendi sınavlarını, öğrenci listesini, konularını ve şablonlarını görür; aynı derse atanmış olsalar bile.</summary>
public class TeacherPrivacyTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Key = "BDACEABDCECABEDDEBAC";
    private readonly StudentTestHost _host = new(factory);

    private Task<int> CourseOfAsync(int examId) => _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync());

    [Fact]
    public async Task Teachers_of_the_same_course_do_not_see_each_others_exams()
    {
        var examId = await CreateReadExamAsync(factory, "GIZLI1", [("3201", "Ali Ak", Key)]); // ogretmen'in sınavı
        var courseId = await CourseOfAsync(examId);
        var paperId = await _host.DbAsync(db => db.StudentExamPapers.Where(p => p.ExamId == examId).Select(p => p.Id).SingleAsync());
        var other = await _host.SignInNewAsync(AppRoles.OgretimElemani, [courseId]);

        // Adresi yazılsa da açılmaz
        foreach (var url in new[]
        {
            $"/Exams/Details/{examId}", $"/Exams/Edit/{examId}", $"/Exams/ScanKey/{examId}", $"/Exams/ScanPaper/{examId}", $"/Exams/CorrectKey/{examId}", $"/Reports/Exam/{examId}",
            $"/Reports/Excel/{examId}", $"/Reports/Similarity/{examId}", $"/Reports/Student/{examId}?paperId={paperId}", $"/Topics/Exam/{examId}", $"/QuestionPaper/Index/{examId}", $"/BulkScan/Index/{examId}"
        })
        {
            var status = (await other.Http.GetAsync(url)).StatusCode;
            Assert.True(status == HttpStatusCode.NotFound, $"{url}: {status}");
        }
        foreach (var url in new[] { $"/Exams/Finalize/{examId}", $"/Exams/FinishReading/{examId}", $"/Exams/ReopenKey/{examId}", $"/Topics/Exam/{examId}", $"/Exams/Edit/{examId}" })
            Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(other.Http, "/Exams/Create", url, ExamFields(courseId))).StatusCode);
        Assert.Equal((ExamStatus.OkumaDevamEdiyor, "GIZLI1"), await _host.DbAsync(async db => { var e = await db.Exams.AsNoTracking().SingleAsync(e => e.Id == examId); return (e.Status, e.Title); }));

        // Listelerde ve sayılarda da yoktur
        foreach (var url in new[] { "/", "/Exams", "/Exams/Review", "/Reports", $"/Courses/Details/{courseId}" })
        {
            var page = await PageAsync(other.Http, url);
            Assert.DoesNotContain($"/Exams/Details/{examId}", page);
            Assert.DoesNotContain($"/Reports/Exam/{examId}", page);
        }
        var api = factory.NewClient();
        await api.LoginAsync(other.UserName, other.Secret);
        Assert.Empty(await api.GetExamsAsync(includeDrafts: true));
        await Assert.ThrowsAsync<ApiException>(() => api.GetExamAsync(examId));

        // Aynı adlı sınavı ikisi de hazırlayabilir: diğerinde böyle bir sınav olduğu buradan anlaşılmaz
        var owner = await _host.LoginAsync("ogretmen");
        foreach (var http in new[] { owner, other.Http })
            Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(http, "/Exams/Create", "/Exams/Create", ExamFields(courseId))).StatusCode);
        Assert.Equal(1, await _host.DbAsync(db => db.Exams.CountAsync(e => e.CreatedById == other.Id)));

        // Sahibi ve dersin kontrol görevlisi görür
        foreach (var http in new[] { owner, await _host.LoginAsync("kontrol") })
            Assert.Contains($"/Exams/Details/{examId}", await PageAsync(http, "/Exams"));
    }

    [Fact]
    public async Task Student_lists_and_topics_are_separate()
    {
        var examId = await CreateReadExamAsync(factory, "GIZLI2", [("3301", "Ali Ak", Key)]);
        var courseId = await CourseOfAsync(examId);
        var owner = await _host.LoginAsync("ogretmen");
        var other = (await _host.SignInNewAsync(AppRoles.OgretimElemani, [courseId])).Http;
        string list = $"/Students/Index/{courseId}", course = $"/Courses/Details/{courseId}";
        async Task FillAsync(HttpClient http, string name, string section)
        {
            await PostAsync(http, list, $"/Students/Add/{courseId}", new() { ["Number"] = "3301", ["FullName"] = name, ["Section"] = section });
            await PostAsync(http, course, $"/Topics/Add?courseId={courseId}", new() { ["topicText"] = "Limit" });
        }

        await FillAsync(owner, "Ali Ak", "A");
        var (rowId, topicId) = await _host.DbAsync(async db => (await db.CourseStudents.Where(s => s.CourseId == courseId).Select(s => s.Id).SingleAsync(), await db.CourseTopics.Where(t => t.CourseId == courseId).Select(t => t.Id).SingleAsync()));
        Assert.DoesNotContain("Ali Ak", await PageAsync(other, list));
        Assert.DoesNotContain("value=\"Limit\"", await PageAsync(other, course));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/Students/Edit/{rowId}")).StatusCode);
        foreach (var url in new[] { $"/Students/Edit/{rowId}", $"/Students/Remove/{rowId}", $"/Students/RenewPassword/{rowId}", $"/Topics/Rename/{topicId}", $"/Topics/Delete/{topicId}" })
            Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(other, list, url, new() { ["name"] = "Ele Geçti", ["FullName"] = "Ele Geçti" })).StatusCode);

        // İkisi de aynı öğrenciyi ve konuyu kendi listesine ekler; öğrencinin adı diğerinin listesindeyken değiştirilemez
        await FillAsync(other, "Bambaşka Ad", "B");
        var others = await PageAsync(other, list);
        Assert.Contains("Ali Ak", others);
        Assert.DoesNotContain("Bambaşka Ad", others);
        Assert.Equal(["A", "B"], await _host.DbAsync(db => db.CourseStudents.Where(s => s.CourseId == courseId).Select(s => s.Section!).OrderBy(s => s).ToListAsync()));
        Assert.Equal(2, await _host.DbAsync(db => db.CourseTopics.CountAsync(t => t.CourseId == courseId)));
        Assert.Contains("1 sınav, 1 öğrenci", await PageAsync(await _host.LoginAsync("yonetici"), course)); // iki listedeki öğrenci bir kez sayılır

        // Raporda sınavı hazırlayanın şubesi görünür
        using (var scope = factory.Services.CreateScope())
        {
            var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
            var exam = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId);
            using var excel = new XLWorkbook(new MemoryStream(reports.ToExcel(await reports.BuildAsync(exam))));
            Assert.Equal("A", excel.Worksheet("Öğrenci Sonuçları").Cell(2, 9).GetString());
        }

        // Birinin listesini boşaltması diğerininkine dokunmaz
        await PostAsync(other, list, $"/Students/Clear/{courseId}", []);
        Assert.Contains("Ali Ak", await PageAsync(owner, list));
        Assert.DoesNotContain("Ali Ak", await PageAsync(other, list));
    }

    [Fact]
    public async Task Templates_are_private_until_their_owner_leaves()
    {
        var (ownerId, _, _) = await _host.AddUserAsync(AppRoles.OgretimElemani);
        int templateId;
        using (var scope = factory.Services.CreateScope())
        {
            var photo = OmrEngineTests.Photo(new Omr.FormFill(Key));
            templateId = (await scope.ServiceProvider.GetRequiredService<TemplateService>().CreateAsync("Kişisel Optik", null, new UploadedFile("bos.jpg", photo), ownerId)).Id;
        }
        // Sınav formunda görünmesi için alanları tanımlanmış sayılır
        await _host.DbAsync(db => db.FormTemplates.Where(t => t.Id == templateId).ExecuteUpdateAsync(s => s.SetProperty(t => t.QuestionCount, 20).SetProperty(t => t.OptionCount, 5)));
        var courseId = await _host.AddCourseAsync("GIZLI4", "ogretmen");
        var http = await _host.LoginAsync("ogretmen");
        string edit = $"/Templates/Edit/{templateId}", newExam = $"/Exams/Create?templateId={templateId}";
        Dictionary<string, string> Exam() => new(ExamFields(courseId)) { ["SheetType"] = "KayitliSablon", ["FormTemplateId"] = $"{templateId}" };
        async Task<HttpStatusCode> ActAsync(string action) => (await PostAsync(http, "/Templates/Create", $"/Templates/{action}/{templateId}", [])).StatusCode;

        async Task AssertHiddenAsync()
        {
            Assert.DoesNotContain("Kişisel Optik", await PageAsync(http, "/Templates"));
            Assert.DoesNotContain("Kişisel Optik", await PageAsync(http, newExam));
            foreach (var url in new[] { edit, $"/Templates/Image/{templateId}" }) Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(url)).StatusCode);
            foreach (var action in new[] { "Duplicate", "ToggleActive", "Rotate", "Delete" }) Assert.Equal(HttpStatusCode.NotFound, await ActAsync(action));
            Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/Exams/Create", "/Exams/Create", Exam())).StatusCode); // numarası gönderilse de seçilemez
            Assert.False(await _host.DbAsync(db => db.Exams.AnyAsync(e => e.CourseId == courseId)));
        }
        await AssertHiddenAsync();

        // Tanıtan hesap kapanınca kurumun ortak şablonu olur: kullanılır ve kopyalanır, değiştirilemez
        await _host.DbAsync(db => db.Users.Where(u => u.Id == ownerId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        Assert.Contains("Kişisel Optik", await PageAsync(http, "/Templates"));
        Assert.Contains("Kişisel Optik", await PageAsync(http, newExam));
        var page = await PageAsync(http, edit);
        Assert.Contains("değiştiremezsiniz", page);
        Assert.DoesNotContain("/Templates/ToggleActive/", page);
        foreach (var action in new[] { "ToggleActive", "Rotate", "Delete" }) Assert.Equal(HttpStatusCode.NotFound, await ActAsync(action));
        Assert.Equal(HttpStatusCode.Redirect, await ActAsync("Duplicate"));
        var copy = await _host.DbAsync(db => db.FormTemplates.AsNoTracking().SingleAsync(t => t.Name == "Kişisel Optik (kopya)"));
        Assert.Equal(await _host.DbAsync(db => Task.FromResult((db.TeacherId(), (int?)db.DemoInstitutionId()))), (copy.CreatedById, copy.InstitutionId));
        Assert.Contains($"/Templates/ToggleActive/{copy.Id}", await PageAsync(http, $"/Templates/Edit/{copy.Id}"));

        // Ortak şablon başka kuruma geçmez
        await _host.DbAsync(async db =>
        {
            var institution = new Institution { Name = "Şablon Kurumu" };
            (await db.FormTemplates.SingleAsync(t => t.Id == templateId)).Institution = institution;
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(edit)).StatusCode);
    }
}

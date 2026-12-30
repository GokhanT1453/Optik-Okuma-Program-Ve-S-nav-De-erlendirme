using System.Net;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Client;
using OptikSinav.Helpers;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>
/// Yönetici ile öğretim elemanının işleri ayrıdır: yönetici hesapları, rolleri, dersleri, atamaları ve kayıtları yönetir;
/// öğretim elemanı yalnızca kendisine atanan derslerde sınav hazırlar.
/// </summary>
public class RoleSeparationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Key = "BDACEABDCECABEDDEBAC";
    private readonly StudentTestHost _host = new(factory);

    private Task<string> IdOfAsync(string user) => _host.DbAsync(db => db.Users.Where(u => u.UserName == user).Select(u => u.Id).SingleAsync());

    private Task<List<string>> CoursesOfAsync(string userId) =>
        _host.DbAsync(db => db.CourseAssignments.Where(a => a.UserId == userId).Select(a => a.Course.Code).OrderBy(c => c).ToListAsync());

    internal static Dictionary<string, string> UserFields(string name, string role) => new()
    {
        ["FullName"] = "Deneme " + name, ["UserName"] = name, ["Email"] = name + "@example.test", ["Role"] = role, ["IsActive"] = "true"
    };

    /// <summary>Aynı adlı birden çok alan gerektiği için (işaretli dersler) form elle kurulur.</summary>
    internal static async Task<HttpResponseMessage> PostUserAsync(HttpClient admin, string url, Dictionary<string, string> fields, params int[] courses)
    {
        var token = System.Text.RegularExpressions.Regex.Match(await admin.GetStringAsync(url), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await admin.PostAsync(url, new FormUrlEncodedContent(
            [.. fields, new("__RequestVerificationToken", token), .. courses.Select(c => new KeyValuePair<string, string>("CourseIds", c.ToString()))]));
    }

    private static void AssertDenied(HttpResponseMessage response, string what) =>
        Assert.Contains("AccessDenied", response.Headers.Location?.ToString() ?? $"{what} açıldı ({response.StatusCode})");

    [Fact]
    public async Task Admin_cannot_open_or_change_exams_even_in_an_assigned_course()
    {
        var examId = await CreateReadExamAsync(factory, "AYRI1", [("3001", "Ali Ak", Key)]); // bütün kullanıcılar, yönetici de atanır
        var courseId = await _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync());
        var admin = await _host.LoginAsync("yonetici");

        foreach (var url in new[]
        {
            "/Exams", "/Exams/Create", "/Exams/Review", $"/Exams/Details/{examId}", $"/Exams/Edit/{examId}", $"/Exams/ScanKey/{examId}", $"/Exams/CorrectKey/{examId}", "/Reports",
            $"/Reports/Exam/{examId}", $"/Reports/Excel/{examId}", $"/Reports/Similarity/{examId}", "/Templates", "/Templates/Create", $"/Students/Index/{courseId}",
            $"/Topics/Exam/{examId}", $"/QuestionPaper/Index/{examId}", $"/BulkScan/Index/{examId}", "/MyResults"
        })
            AssertDenied(await admin.GetAsync(url), url);
        foreach (var url in new[] { $"/Exams/Finalize/{examId}", $"/Exams/ReopenKey/{examId}", $"/Exams/FinishReading/{examId}", "/Exams/Create", $"/Students/Clear/{courseId}", $"/Topics/Add?courseId={courseId}" })
            AssertDenied(await PostAsync(admin, "/Courses/Create", url, []), url);

        // Ders sayfasında sınavların adı ve sonuçları yoktur, yalnızca sayısı
        var page = await PageAsync(admin, $"/Courses/Details/{courseId}");
        Assert.Contains("1 sınav, 0 öğrenci", page);
        Assert.DoesNotContain("/Exams/", page);
        Assert.DoesNotContain("/Students/", page);

        // Telefon uygulaması aynı kuralla çalışır
        var api = factory.NewClient();
        await api.LoginAsync("yonetici", factory.PasswordOf("yonetici"));
        Assert.False((await api.GetMeAsync()).CanApprove);
        await Assert.ThrowsAsync<ApiException>(() => api.GetExamsAsync());
        await Assert.ThrowsAsync<ApiException>(() => api.GetExamAsync(examId));
    }

    [Fact]
    public async Task Teacher_cannot_add_edit_or_assign_courses()
    {
        var own = await _host.AddCourseAsync("AYRI2", "ogretmen");
        var other = await _host.AddCourseAsync("AYRI3");
        var http = await _host.LoginAsync("ogretmen");
        var teacherId = await IdOfAsync("ogretmen");

        foreach (var url in new[] { "/Courses/Create", $"/Courses/Edit/{own}", "/Users", "/Users/Create", "/AuditLogs" }) AssertDenied(await http.GetAsync(url), url);
        var course = new Dictionary<string, string> { ["Code"] = "KENDI1", ["Name"] = "Kendi Dersim", ["Term"] = "2026-2027 Güz", ["userId"] = teacherId };
        foreach (var url in new[] { "/Courses/Create", $"/Courses/Edit/{own}", $"/Courses/Assign/{other}", $"/Courses/Unassign/{own}?assignmentId=1", $"/Courses/Delete/{own}" })
            AssertDenied(await PostAsync(http, "/Exams/Create", url, course), url);
        Assert.False(await _host.DbAsync(db => db.Courses.AnyAsync(c => c.Code == "KENDI1")));
        Assert.True(await _host.DbAsync(db => db.Courses.AnyAsync(c => c.Id == own && c.Code == "AYRI2")));

        // Ders listesinde ve sınav formunda yalnızca atanan dersler vardır; ders ekleme bağlantısı yoktur
        foreach (var url in new[] { "/Courses", "/Exams/Create", "/" })
        {
            var page = await PageAsync(http, url);
            Assert.DoesNotContain("AYRI3", page);
            Assert.DoesNotContain("/Courses/Create", page);
        }
        Assert.Contains("(AYRI2, ", await PageAsync(http, "/Exams/Create"));
        Assert.DoesNotContain($"/Courses/Edit/{own}", await PageAsync(http, $"/Courses/Details/{own}"));

        // Atanmadığı dersin numarası elle gönderilse de sınav açılmaz
        var refused = await PostAsync(http, "/Exams/Create", "/Exams/Create", ExamFields(other));
        Assert.Contains("Listeden bir ders seçin", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.False(await _host.DbAsync(db => db.Exams.AnyAsync(e => e.CourseId == other)));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/Exams/PreviewTitle?courseId={other}&examType=Final")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(http, "/Exams/Create", "/Exams/Create", ExamFields(own))).StatusCode);
    }

    [Fact]
    public async Task Admin_assigns_courses_from_the_user_form_and_exams_stay_with_their_owner()
    {
        var examId = await CreateReadExamAsync(factory, "ATAMA1", [("3101", "Ali Ak", Key)]);
        var first = await _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync());
        var second = await _host.AddCourseAsync("ATAMA2");
        var admin = await _host.LoginAsync("yonetici");

        // Yeni öğretim elemanı hesabı, derslerinden biriyle açılır
        var name = "hoca-" + Guid.NewGuid().ToString("N")[..8];
        var fields = UserFields(name, AppRoles.OgretimElemani);
        var created = await PostUserAsync(admin, "/Users/Create", fields, first);
        var temporary = await Secrets.TemporaryAsync(created);
        Assert.Contains("1 derse atandı", WebUtility.HtmlDecode(await created.Content.ReadAsStringAsync()));
        var id = await IdOfAsync(name);
        Assert.Equal(["ATAMA1"], await CoursesOfAsync(id));

        // Dersi görür ama aynı derste başkasının hazırladığı sınavı görmez
        var (teacher, _) = await _host.SignInAsync(name, temporary);
        await Secrets.ChooseOwnAsync(teacher, temporary);
        Assert.Contains("Bu derste hazırladığınız sınav yok", await PageAsync(teacher, $"/Courses/Details/{first}"));
        Assert.Equal(HttpStatusCode.NotFound, (await teacher.GetAsync($"/Exams/Details/{examId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await teacher.GetAsync($"/Reports/Exam/{examId}")).StatusCode);

        // Düzenlerken işaretler değişir; kayıtlara yazılır
        var edit = $"/Users/Edit/{id}";
        Assert.Matches($"value=\"{first}\" checked=\"checked\"", await PageAsync(admin, edit));
        Assert.Equal(HttpStatusCode.Redirect, (await PostUserAsync(admin, edit, fields, second)).StatusCode);
        Assert.Equal(["ATAMA2"], await CoursesOfAsync(id));
        Assert.Equal(HttpStatusCode.NotFound, (await teacher.GetAsync($"/Courses/Details/{first}")).StatusCode);
        Assert.Equal(["DerseKullaniciAtandi", "DerseKullaniciAtandi", "DerstenKullaniciCikarildi"],
            await _host.DbAsync(db => db.AuditLogs.Where(l => l.EntityName == "Course" && l.Details!.StartsWith(name)).Select(l => l.Action).OrderBy(a => a).ToListAsync()));

        // Hatalı formda işaretler kaybolmaz
        var invalid = await PostUserAsync(admin, edit, new(fields) { ["Email"] = "" }, first, second);
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Matches($"value=\"{first}\" checked=\"checked\"", await invalid.Content.ReadAsStringAsync());

        // Yönetici olursa derslerden çıkar; gönderilen işaretler dikkate alınmaz
        Assert.Equal(HttpStatusCode.Redirect, (await PostUserAsync(admin, edit, UserFields(name, AppRoles.Yonetici), first, second)).StatusCode);
        Assert.Empty(await CoursesOfAsync(id));
    }

    [Fact]
    public async Task Course_page_assigns_only_active_staff_and_panel_shows_courses_without_a_teacher()
    {
        var admin = await _host.LoginAsync("yonetici");
        var courseId = await _host.AddCourseAsync("ATAMA3");
        var (assistantId, _, _) = await _host.AddUserAsync(AppRoles.KontrolGorevlisi);
        var (teacherId, teacher, _) = await _host.AddUserAsync(AppRoles.OgretimElemani);
        var (passiveId, _, _) = await _host.AddUserAsync(AppRoles.OgretimElemani);
        await _host.DbAsync(db => db.Users.Where(u => u.Id == passiveId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        var adminId = await IdOfAsync("yonetici");
        var details = $"/Courses/Details/{courseId}";
        async Task<bool> WaitingAsync() => System.Text.RegularExpressions.Regex.IsMatch(await PageAsync(admin, "/"), $"id=\"atanmamis\".*{details}\"", System.Text.RegularExpressions.RegexOptions.Singleline);
        Task<HttpResponseMessage> AssignAsync(string userId) => PostAsync(admin, details, $"/Courses/Assign/{courseId}", new() { ["userId"] = userId });

        Assert.True(await WaitingAsync());
        var page = await PageAsync(admin, details);
        Assert.Contains($"value=\"{teacherId}\"", page);
        Assert.DoesNotContain($"value=\"{passiveId}\"", page);
        Assert.DoesNotContain($"value=\"{adminId}\"", page);
        foreach (var refused in new[] { passiveId, adminId, await IdOfAsync("ogrenci") }) Assert.Equal(HttpStatusCode.NotFound, (await AssignAsync(refused)).StatusCode);

        // Yalnızca kontrol görevlisi olan derste sınav hazırlanamaz: panelde beklemeye devam eder
        Assert.Equal(HttpStatusCode.Redirect, (await AssignAsync(assistantId)).StatusCode);
        Assert.True(await WaitingAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await AssignAsync(teacherId)).StatusCode);
        Assert.False(await WaitingAsync());
        Assert.Contains("Deneme " + teacher, await PageAsync(admin, "/Courses"));

        // Öğretim elemanı pasifleşince ders yeniden bekleyenlere düşer
        await _host.DbAsync(db => db.Users.Where(u => u.Id == teacherId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        Assert.True(await WaitingAsync());
    }

    [Fact]
    public async Task Teacher_without_courses_is_told_to_ask_the_admin()
    {
        var http = (await _host.SignInNewAsync(AppRoles.OgretimElemani)).Http;
        Assert.Contains("Size henüz ders atanmadı", await PageAsync(http, "/"));
        Assert.Contains("Size atanmış ders yok", await PageAsync(http, "/Courses"));
        var form = await PageAsync(http, "/Exams/Create");
        Assert.Contains("Size atanmış ders yok", form);
        Assert.DoesNotContain("name=\"CourseId\"", form);
    }
}

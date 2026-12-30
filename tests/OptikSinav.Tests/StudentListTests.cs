using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;
using OptikSinav.BLL;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>Öğretim elemanının ders öğrenci listesi: elle ve Excel'den ekleme, düzenleme, yetki.</summary>
public class StudentListTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly StudentTestHost _host = new(factory);

    private Task<List<string>> ListAsync(int courseId) => _host.DbAsync(db => db.CourseStudents.Where(s => s.CourseId == courseId)
        .OrderBy(s => s.Student.StudentNumber).Select(s => s.Student.StudentNumber + "|" + s.Student.FullName + "|" + s.Section).ToListAsync());

    private static Task<HttpResponseMessage> AddAsync(HttpClient http, int courseId, string number, string name, string section) =>
        PostAsync(http, $"/Students/Index/{courseId}", $"/Students/Add/{courseId}", new() { ["Number"] = number, ["FullName"] = name, ["Section"] = section });

    private static async Task<string> UploadAsync(HttpClient http, int courseId, string name, byte[] bytes)
    {
        var response = await PostAsync(http, $"/Students/Index/{courseId}", $"/Students/Upload/{courseId}", [], ("file", name, bytes));
        return response.StatusCode == HttpStatusCode.Redirect
            ? await PageAsync(http, response.Headers.Location!.ToString())
            : WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static byte[] Save(XLWorkbook book)
    {
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    [Fact]
    public async Task Teacher_adds_edits_and_removes_students_by_hand()
    {
        var courseId = await _host.AddCourseAsync("ELLE1", "ogretmen");
        var http = await _host.LoginAsync("ogretmen");
        Assert.Contains($"href=\"/Students/Index/{courseId}\"", await PageAsync(http, $"/Courses/Details/{courseId}"));

        var added = await AddAsync(http, courseId, " 3001 ", " Ayşe  Yılmaz ", "A");
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(["3001|Ayşe Yılmaz|A"], await ListAsync(courseId));
        Assert.Contains("name=\"Section\" value=\"A\"", await PageAsync(http, added.Headers.Location!.ToString())); // sıradaki öğrenci için şube hazır

        await AddAsync(http, courseId, "3001", "Ayşe Yılmaz", "A");
        Assert.Contains("zaten listede", await PageAsync(http, $"/Students/Index/{courseId}"));
        foreach (var (number, name, expected) in new[] { ("30x1", "Ali Ak", "yalnızca rakam"), ("", "Ali Ak", "numarasını yazın"), ("3002", " ", "Ad soyad yazın") })
        {
            var wrong = await AddAsync(http, courseId, number, name, "A");
            Assert.Contains(expected, WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync()));
        }
        Assert.Single(await ListAsync(courseId));

        var row = await _host.DbAsync(db => db.CourseStudents.SingleAsync(s => s.CourseId == courseId));
        await PostAsync(http, $"/Students/Edit/{row.Id}", $"/Students/Edit/{row.Id}", new() { ["FullName"] = "Ayşe Yıldız", ["Section"] = "B", ["Number"] = "9999" });
        Assert.Equal(["3001|Ayşe Yıldız|B"], await ListAsync(courseId)); // gönderilen numara dikkate alınmaz

        await PostAsync(http, $"/Students/Index/{courseId}", $"/Students/Remove/{row.Id}", []);
        Assert.Empty(await ListAsync(courseId));
        Assert.False(await _host.DbAsync(db => db.Students.AnyAsync(s => s.StudentNumber == "3001"))); // hiçbir yerde kullanılmayan kayıt kalmaz
        var actions = await _host.DbAsync(db => db.AuditLogs.Where(l => l.Details!.Contains("3001")).Select(l => l.Action).ToListAsync());
        Assert.Equal(["OgrencilerEklendi", "OgrenciGuncellendi", "OgrencilerListedenCikarildi"], actions);
    }

    [Fact]
    public async Task Excel_list_is_added_and_updated_when_uploaded_again()
    {
        var courseId = await _host.AddCourseAsync("EXCEL1", "ogretmen");
        var http = await _host.LoginAsync("ogretmen");

        // Örnek dosya doldurulup yüklenir; numaralar metin, sayı ve sıfır dolgulu sayı olabilir
        using var sample = new XLWorkbook(new MemoryStream(await http.GetByteArrayAsync("/Students/Sample")));
        var sheet = sample.Worksheets.First();
        (sheet.Cell(2, 1).Value, sheet.Cell(2, 2).Value, sheet.Cell(2, 3).Value) = ("0041001", "Ali Ak", "A");
        sheet.Cell(3, 1).Style.NumberFormat.Format = "General";
        (sheet.Cell(3, 1).Value, sheet.Cell(3, 2).Value, sheet.Cell(3, 3).Value) = (202612345678, "Banu Boz", "A");
        sheet.Cell(4, 1).Style.NumberFormat.Format = "00000000";
        (sheet.Cell(4, 1).Value, sheet.Cell(4, 2).Value, sheet.Cell(4, 3).Value) = (41003, "Can Cam", 2);
        sheet.Cell(5, 1).Style.NumberFormat.Format = "#,##0";
        (sheet.Cell(5, 1).Value, sheet.Cell(5, 2).Value) = (4100412, "Derya Dal");
        (sheet.Cell(6, 1).Value, sheet.Cell(6, 2).Value) = ("41-X", "Yanlış No");

        var page = await UploadAsync(http, courseId, "liste.xlsx", Save(sample));
        Assert.Contains("4 öğrenci eklendi", page);
        Assert.Contains("6. satır: \"41-X\"", page);
        Assert.Equal(["00041003|Can Cam|2", "0041001|Ali Ak|A", "202612345678|Banu Boz|A", "4100412|Derya Dal|"], await ListAsync(courseId));

        // Aynı liste yeniden yüklenince yinelenmez; değişen ad ve şube güncellenir, yazmayan şube korunur
        var csv = "Öğrenci No;Ad Soyad;Şube\r\n0041001;Ali Akın;B\r\n202612345678;Banu Boz;\r\n4100412;Derya Dal;\r\n41005;Ece Er;C\r\n";
        page = await UploadAsync(http, courseId, "liste.csv", CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetBytes(csv));
        Assert.Contains("1 öğrenci eklendi, 1 öğrencinin bilgisi güncellendi, 2 öğrenci zaten listedeydi.", page);
        Assert.Equal(["00041003|Can Cam|2", "0041001|Ali Akın|B", "202612345678|Banu Boz|A", "4100412|Derya Dal|", "41005|Ece Er|C"], await ListAsync(courseId));

        // Okunamayan dosyalar açıklanır, liste değişmez
        Assert.Contains("sütunları bulunamadı", await UploadAsync(http, courseId, "bos.csv", "Yalnızca bir başlık"u8.ToArray()));
        Assert.Contains("Eski Excel biçimi", await UploadAsync(http, courseId, "eski.xls", [1, 2, 3]));
        Assert.Contains("açılamadı", await UploadAsync(http, courseId, "bozuk.xlsx", [1, 2, 3]));
        Assert.Equal(5, (await ListAsync(courseId)).Count);

        // Yükleme sonucunun adresi yeniden açılırsa liste gelir
        foreach (var action in new[] { "Upload", "Add", "OpenAccounts" })
            Assert.Equal($"/Students/Index/{courseId}", (await http.GetAsync($"/Students/{action}/{courseId}")).Headers.Location!.ToString());

        await PostAsync(http, $"/Students/Index/{courseId}", $"/Students/Clear/{courseId}", []);
        Assert.Empty(await ListAsync(courseId));
    }

    [Fact]
    public async Task Sections_on_separate_sheets_and_pasted_rows_are_read()
    {
        var courseId = await _host.AddCourseAsync("SAYFA1", "ogretmen");
        var http = await _host.LoginAsync("ogretmen");
        using var book = new XLWorkbook();
        book.AddWorksheet("Kapak").Cell(1, 1).Value = "2026-2027 Güz";
        foreach (var (name, number, person) in new[] { ("A", 5001, "Ali Ak"), ("B", 5002, "Banu Boz") })
        {
            var sheet = book.AddWorksheet(name + " Şubesi");
            (sheet.Cell(4, 2).Value, sheet.Cell(4, 3).Value, sheet.Cell(4, 4).Value) = ("Öğrenci No", "Ad Soyad", "Şube");
            (sheet.Cell(5, 2).Value, sheet.Cell(5, 3).Value, sheet.Cell(5, 4).Value) = (number, person, name);
            (sheet.Cell(6, 2).Value, sheet.Cell(6, 3).Value) = ("?", "Eksik " + name);
        }
        var page = await UploadAsync(http, courseId, "subeler.xlsx", Save(book));
        Assert.Contains("6. satır: \"B Şubesi\" sayfası:", page);
        Assert.Equal(["5001|Ali Ak|A", "5002|Banu Boz|B"], await ListAsync(courseId));

        await PostAsync(http, $"/Students/Index/{courseId}", $"/Students/Upload/{courseId}", new() { ["text"] = "Öğrenci No\tAd Soyad\tŞube\n5003\tCan Cam\tB" });
        Assert.Equal(3, (await ListAsync(courseId)).Count);
    }

    [Fact]
    public async Task Only_the_teacher_of_the_course_can_open_the_list()
    {
        var courseId = await _host.AddCourseAsync("YETKI1", "ogretmen", "kontrol", "ogrenci");
        var otherId = await _host.AddCourseAsync("YETKI2");
        var http = await _host.LoginAsync("ogretmen");
        await AddAsync(http, courseId, "6001", "Ali Ak", "A");
        var rowId = await _host.DbAsync(db => db.CourseStudents.Where(s => s.CourseId == courseId).Select(s => s.Id).SingleAsync());

        foreach (var user in new[] { "kontrol", "ogrenci" })
            foreach (var url in new[] { $"/Students/Index/{courseId}", $"/Students/Edit/{rowId}" })
                Assert.Contains("AccessDenied", (await (await _host.LoginAsync(user)).GetAsync(url)).Headers.Location!.ToString());

        // Başka dersin listesi: sayfası, eklemesi ve oradaki öğrenci
        await _host.DbAsync(async db =>
        {
            db.CourseStudents.Add(new CourseStudent { CourseId = otherId, Student = new Student { StudentNumber = "6002", FullName = "Yabancı Öğrenci", InstitutionId = db.DemoInstitutionId() } });
            return await db.SaveChangesAsync();
        });
        var foreignId = await _host.DbAsync(db => db.CourseStudents.Where(s => s.CourseId == otherId).Select(s => s.Id).SingleAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/Students/Index/{otherId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/Students/Edit/{foreignId}")).StatusCode);
        foreach (var action in new[] { $"Add/{otherId}", $"Upload/{otherId}", $"Clear/{otherId}", $"OpenAccounts/{otherId}", $"Remove/{foreignId}", $"RenewPassword/{foreignId}" })
            Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(http, $"/Students/Index/{courseId}", "/Students/" + action, new() { ["Number"] = "1", ["FullName"] = "A" })).StatusCode);

        // Başkasının listesindeki öğrenci kendi listesine eklenebilir ama adı değiştirilemez
        await AddAsync(http, courseId, "6002", "Bambaşka Ad", "B");
        Assert.Contains("değiştirilmedi", await PageAsync(http, $"/Students/Index/{courseId}"));
        Assert.Equal(["6001|Ali Ak|A", "6002|Yabancı Öğrenci|B"], await ListAsync(courseId));
        var sharedId = await _host.DbAsync(db => db.CourseStudents.Where(s => s.CourseId == courseId && s.Student.StudentNumber == "6002").Select(s => s.Id).SingleAsync());
        await PostAsync(http, $"/Students/Edit/{sharedId}", $"/Students/Edit/{sharedId}", new() { ["FullName"] = "Bambaşka Ad", ["Section"] = "C" });
        Assert.Equal("6002|Yabancı Öğrenci|C", (await ListAsync(courseId))[1]);
    }

    [Fact]
    public async Task Listed_name_and_section_are_used_in_the_report()
    {
        var examId = await CreateReadExamAsync(factory, "SUBE1", [("7001", "Al1 A.", "BDACEABDCECABEDDEBAC"), ("7002", "Banu Boz", "BDACEABDCE----------")]);
        var courseId = await _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync());
        var http = await _host.LoginAsync("ogretmen");
        Assert.DoesNotContain("<th class=\"text-center\">Şube</th>", await PageAsync(http, $"/Reports/Exam/{examId}"));

        // Kâğıttan yanlış okunan ad, listedeki adla düzelir
        await AddAsync(http, courseId, "7001", "Ali Ak", "A");
        var page = await PageAsync(http, $"/Reports/Exam/{examId}");
        Assert.Contains("<th class=\"text-center\">Şube</th>", page);
        Assert.Contains("Ali Ak</a>", page);
        Assert.DoesNotContain("Al1 A.", page);

        using var scope = factory.Services.CreateScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
        var exam = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Exams.Include(e => e.Course).FirstAsync(e => e.Id == examId);
        using var excel = new XLWorkbook(new MemoryStream(reports.ToExcel(await reports.BuildAsync(exam))));
        var results = excel.Worksheet("Öğrenci Sonuçları");
        Assert.Equal(["Şube", "A", ""], Enumerable.Range(1, 3).Select(r => results.Cell(r, 9).GetString()));

        // Listeden çıkarılınca sonucu ve kaydı durur
        await PostAsync(http, $"/Students/Index/{courseId}", $"/Students/Clear/{courseId}", []);
        Assert.Contains("Ali Ak</a>", await PageAsync(http, $"/Reports/Exam/{examId}"));
    }
}

/// <summary>Öğrenci hesapları: açma, ilk şifre, yalnızca kendi sonuçlarını görme ve eski Rapor İzleyici rolü.</summary>
public class StudentAccountTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly StudentTestHost _host = new(factory);

    private static Dictionary<string, string> Passwords(string page) =>
        Regex.Matches(page, "<td>(\\d+)</td>\\s*<td><code>([^<]+)</code></td>").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

    private static async Task<string> PostPageAsync(HttpClient http, string page, string action)
    {
        var response = await PostAsync(http, page, action, []);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore); // şifreler tarayıcıda saklanmaz
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Student_signs_in_with_the_given_password_and_sees_only_own_final_results()
    {
        const string key = "BDACEABDCECABEDDEBAC";
        var examId = await CreateReadExamAsync(factory, "OGR1", [("8001", "Ali Ak", key), ("8002", "Banu Boz", "BDACEABDCE----------")]);
        var courseId = await _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync());
        var teacher = await _host.LoginAsync("ogretmen");
        var list = $"/Students/Index/{courseId}";
        await PostAsync(teacher, list, $"/Students/Upload/{courseId}", new() { ["text"] = "Öğrenci No;Ad Soyad;Şube\n8001;Ali Ak;A\n8002;Banu Boz;A" });

        // Öğretim elemanı sınıfa hesap açar; şifreler bir kez görünür
        var first = Passwords(await PostPageAsync(teacher, list, $"/Students/OpenAccounts/{courseId}"));
        Assert.Equal(["8001", "8002"], first.Keys.Order());
        Assert.NotEqual(first["8001"], first["8002"]);
        Assert.DoesNotContain(first["8001"], await PageAsync(teacher, list));
        Assert.False(await _host.DbAsync(db => db.AuditLogs.AnyAsync(l => l.Details!.Contains(first["8001"]))));
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(teacher, list, $"/Students/OpenAccounts/{courseId}", [])).StatusCode); // yeniden açılmaz

        // Şifreyi kaybeden öğrenciye yenisi verilir
        var rowId = await _host.DbAsync(db => db.CourseStudents.Where(s => s.CourseId == courseId && s.Student.StudentNumber == "8002").Select(s => s.Id).SingleAsync());
        var renewed = Passwords(await PostPageAsync(teacher, list, $"/Students/RenewPassword/{rowId}"));
        Assert.NotEqual(first["8002"], renewed["8002"]);
        Assert.Equal(HttpStatusCode.OK, (await _host.SignInAsync("8002", first["8002"])).Response.StatusCode); // eskisi geçmez

        // İlk girişte sonuçlardan önce kendi şifresini belirler
        var (student, login) = await _host.SignInAsync("8002", renewed["8002"]);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        foreach (var url in new[] { "/", "/MyResults" }) Assert.Equal("/Account#sifre", (await student.GetAsync(url)).Headers.Location!.ToString());
        Assert.Contains("Kendi şifrenizi belirleyin", await PageAsync(student, "/Account"));
        var own = await Secrets.ChooseOwnAsync(student, renewed["8002"]);
        Assert.Equal("/MyResults", (await student.GetAsync("/")).Headers.Location!.ToString());
        Assert.DoesNotContain("Kendi şifrenizi belirleyin", await PageAsync(student, "/Account"));

        // Kesinleşmeyen sınav görünmez
        var (mine, others) = await _host.DbAsync(async db => (
            await db.StudentExamPapers.Where(p => p.ExamId == examId && p.ReadStudentNumber == "8002").Select(p => p.Id).SingleAsync(),
            await db.StudentExamPapers.Where(p => p.ExamId == examId && p.ReadStudentNumber == "8001").Select(p => p.Id).SingleAsync()));
        Assert.Contains("Henüz açıklanmış bir sonucunuz yok", await PageAsync(student, "/MyResults"));
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync($"/MyResults/Paper/{mine}")).StatusCode);

        await _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExamStatus.Kesinlesti)));
        var page = await PageAsync(student, "/MyResults");
        Assert.Contains($"/MyResults/Paper/{mine}\"", page);
        Assert.Contains(">50</span>", page);
        Assert.Equal(["Sonuçlarım"], Regex.Matches(page, "class=\"rail-link[^>]*href=[^>]*>.*?<span class=\"rail-label\">([^<]+)<", RegexOptions.Singleline).Select(m => m.Groups[1].Value));
        var card = await PageAsync(student, $"/MyResults/Paper/{mine}");
        Assert.Contains("Banu Boz", card);
        Assert.DoesNotContain("Ali Ak", card);
        Assert.DoesNotContain("8001", card);
        Assert.DoesNotContain("/Reports/", card);

        // Başkasının sonucu, sınıf raporu ve yönetim sayfaları kapalıdır (derse atanmış olsa bile)
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync($"/MyResults/Paper/{others}")).StatusCode);
        foreach (var url in new[] { "/Reports", $"/Reports/Exam/{examId}", $"/Reports/Student/{examId}?paperId={others}", $"/Reports/Student/{examId}?paperId={mine}", $"/Reports/Excel/{examId}", "/Courses", $"/Courses/Details/{courseId}", "/Exams", $"/Exams/Details/{examId}", list, "/Users", "/Templates", $"/QuestionPaper/Index/{examId}", $"/BulkScan/Index/{examId}" })
            Assert.Contains("AccessDenied", (await student.GetAsync(url)).Headers.Location?.ToString() ?? url + " açıldı");

        // Kendi şifresini belirleyen öğrencininkini öğretim elemanı değiştiremez, yönetici değiştirebilir
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(teacher, list, $"/Students/RenewPassword/{rowId}", [])).StatusCode);
        Assert.Contains("yalnızca yönetici", await PageAsync(teacher, list));
        Assert.Equal(HttpStatusCode.Redirect, (await _host.SignInAsync("8002", own)).Response.StatusCode);

        var accountId = await _host.DbAsync(db => db.Users.Where(u => u.UserName == "8002").Select(u => u.Id).SingleAsync());
        var given = await Secrets.TemporaryAsync(await PostAsync(await _host.LoginAsync("yonetici"), $"/Users/Edit/{accountId}", $"/Users/RenewPassword/{accountId}", []));
        var (again, _) = await _host.SignInAsync("8002", given);
        Assert.Equal("/Account#sifre", (await again.GetAsync("/MyResults")).Headers.Location!.ToString()); // yöneticinin verdiği de ilk şifredir
    }

    [Fact]
    public async Task Student_can_change_only_the_email_and_password()
    {
        var student = await _host.LoginAsync("ogrenci");
        var page = await PageAsync(student, "/Account");
        Assert.Contains("2026100", page + await PageAsync(student, "/MyResults"));
        Assert.DoesNotContain("name=\"FullName\"", page);
        Assert.DoesNotContain("name=\"UserName\"", page);

        var before = await _host.DbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.UserName == "ogrenci"));
        var saved = await PostAsync(student, "/Account", "/Account", new()
        {
            ["FullName"] = "Başka Biri", ["UserName"] = "8001", ["Email"] = "", ["StudentId"] = "1", ["StudentNumber"] = "8001", ["AccountPassword"] = factory.PasswordOf("ogrenci")
        });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var after = await _host.DbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == before.Id));
        Assert.Equal((before.FullName, before.UserName, before.StudentId, null), (after.FullName, after.UserName, after.StudentId, after.Email)); // e-posta öğrencide boş kalabilir

        // Telefon uygulaması: yalnızca Sonuçlarım
        var api = factory.NewClient();
        await api.LoginAsync("ogrenci", factory.PasswordOf("ogrenci"));
        Assert.Equal(new(false, false, false, false, false, Courses: false, OwnResults: true), (await api.GetMeAsync()).Menu);
    }

    [Fact]
    public async Task Admin_creates_student_accounts_and_converts_old_report_viewers()
    {
        var admin = await _host.LoginAsync("yonetici");
        var form = await PageAsync(admin, "/Users/Create");
        Assert.Contains("value=\"Ogrenci\"", form);
        Assert.DoesNotContain("RaporIzleyici", form);

        Task<HttpResponseMessage> CreateAsync(string role, string user, string number, string email) => PostAsync(admin, "/Users/Create", "/Users/Create", new()
        {
            ["FullName"] = "Deniz Er", ["UserName"] = user, ["Email"] = email, ["Role"] = role, ["StudentNumber"] = number, ["IsActive"] = "true", ["OldRole"] = "RaporIzleyici"
        });
        async Task<string> RefusedAsync(string role, string number, string email)
        {
            var response = await CreateAsync(role, "deneme-" + Guid.NewGuid().ToString("N")[..6], number, email);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.DoesNotContain("Geçici Şifre", page); // hesap açılmadı
            return page;
        }
        Assert.Contains("öğrenci numarası zorunludur", await RefusedAsync(AppRoles.Ogrenci, "", ""));
        Assert.Contains("E-posta zorunludur", await RefusedAsync(AppRoles.KontrolGorevlisi, "", ""));
        Assert.Contains("Rol seçiniz", await RefusedAsync(AppRoles.RaporIzleyici, "", "a@example.test")); // eski rol yeni hesaba verilmez
        Assert.Contains("e-posta adresi zaten kullanılıyor", await RefusedAsync(AppRoles.KontrolGorevlisi, "", "ogretmen@optiksinav.local"));

        await Secrets.TemporaryAsync(await CreateAsync(AppRoles.Ogrenci, "deniz", "9001", ""));
        Assert.Contains("zaten bir hesabı var (deniz)", await RefusedAsync(AppRoles.Ogrenci, "9001", ""));
        Assert.Contains("deniz", await PageAsync(admin, "/Users?students=true"));
        Assert.DoesNotContain("<td>deniz</td>", await PageAsync(admin, "/Users"));

        // Eski Rapor İzleyici hesabı çalışmaya devam eder: yalnızca kesinleşmiş sınavın raporu
        var examId = await CreateReadExamAsync(factory, "ESKIROL1", [("9002", "Ece Er", "BDACEABDCECABEDDEBAC")]);
        var courseId = await _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync());
        var secret = Secrets.New();
        string viewerId;
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = "izleyici", Email = "izleyici@example.test", FullName = "Eski İzleyici", CourseAssignments = [new CourseAssignment { CourseId = courseId }],
                InstitutionId = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().DemoInstitutionId()
            };
            Assert.True((await users.CreateAsync(user, secret)).Succeeded);
            await users.AddToRoleAsync(user, AppRoles.RaporIzleyici);
            viewerId = user.Id;
        }
        var (viewer, _) = await _host.SignInAsync("izleyici", secret);
        Assert.Equal(["Panel", "Dersler", "Raporlar"], Regex.Matches(await PageAsync(viewer, "/"), "class=\"rail-link[^>]*href=[^>]*>.*?<span class=\"rail-label\">([^<]+)<", RegexOptions.Singleline).Select(m => m.Groups[1].Value));
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/Reports/Exam/{examId}")).StatusCode);
        await _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExamStatus.Kesinlesti)));
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/Reports/Exam/{examId}")).StatusCode);

        // Yönetici onu öğrenciye çevirir: ders ataması kalkar, sınıf raporu kapanır
        var edit = $"/Users/Edit/{viewerId}";
        Assert.Contains("Rapor İzleyici (eski rol)", await PageAsync(admin, edit));
        var converted = await PostAsync(admin, edit, edit, new()
        {
            ["FullName"] = "Ece Er", ["UserName"] = "izleyici", ["Email"] = "", ["Role"] = AppRoles.Ogrenci, ["StudentNumber"] = "9002", ["IsActive"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, converted.StatusCode);
        Assert.False(await _host.DbAsync(db => db.CourseAssignments.AnyAsync(a => a.UserId == viewerId)));
        var (student, _) = await _host.SignInAsync("izleyici", secret);
        Assert.Contains("AccessDenied", (await student.GetAsync($"/Reports/Exam/{examId}")).Headers.Location!.ToString());
        Assert.Contains("/MyResults/Paper/", await PageAsync(student, "/MyResults")); // şifresini kendisi biliyordu: yeniden sorulmaz
    }
}

/// <summary>Öğrenci testlerinin ortak yardımcıları. Oturumlar paylaşılır; her testte yeniden giriş, giriş deneme sınırına takılır.</summary>
internal sealed class StudentTestHost(ApiFactory factory)
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ApiFactory, Dictionary<string, HttpClient>> Sessions = [];

    public async Task<HttpClient> LoginAsync(string user)
    {
        var sessions = Sessions.GetOrCreateValue(factory);
        if (sessions.TryGetValue(user, out var session)) return session;
        var (http, response) = await SignInAsync(user, factory.PasswordOf(user));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return sessions[user] = http;
    }

    public async Task<(HttpClient Http, HttpResponseMessage Response)> SignInAsync(string user, string password)
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        return (http, await PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = user, ["Password"] = password }));
    }

    public async Task<T> DbAsync<T>(Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    public Task<int> AddCourseAsync(string code, params string[] users) => DbAsync(async db =>
    {
        var ids = await db.Users.Where(u => users.Contains(u.UserName)).Select(u => u.Id).ToListAsync();
        var course = new Course { Code = code, Name = "Deneme", Term = "2026-2027 Güz", InstitutionId = db.DemoInstitutionId(), Assignments = [.. ids.Select(id => new CourseAssignment { UserId = id })] };
        db.Courses.Add(course);
        await db.SaveChangesAsync();
        return course.Id;
    });

    /// <summary>Testin kendi hesabı: ortak demo hesapların atamaları ve kurumu değişmesin.</summary>
    /// <param name="institutionId">Verilmezse demo kurum.</param>
    public async Task<(string Id, string UserName, string Secret)> AddUserAsync(string role, int[]? courses = null, int? institutionId = null)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var name = "kisi-" + Guid.NewGuid().ToString("N")[..8];
        var secret = Secrets.New();
        var user = new ApplicationUser
        {
            UserName = name, Email = name + "@example.test", FullName = "Deneme " + name, CourseAssignments = [.. (courses ?? []).Select(c => new CourseAssignment { CourseId = c })],
            InstitutionId = institutionId ?? scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().DemoInstitutionId()
        };
        Assert.True((await users.CreateAsync(user, secret)).Succeeded);
        await users.AddToRoleAsync(user, role);
        return (user.Id, name, secret);
    }

    /// <summary>Yeni hesap açar ve onunla giriş yapar.</summary>
    public async Task<(HttpClient Http, string Id, string UserName, string Secret)> SignInNewAsync(string role, int[]? courses = null, int? institutionId = null)
    {
        var (id, name, secret) = await AddUserAsync(role, courses, institutionId);
        var (http, response) = await SignInAsync(name, secret);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return (http, id, name, secret);
    }
}

/// <summary>Veritabanına doğrudan yazılan test kayıtlarının kurumu ve sahibi: demo kurum ve demo öğretim elemanı.</summary>
internal static class DemoData
{
    public static int DemoInstitutionId(this ApplicationDbContext db) => db.Institutions.Where(i => i.Name == DbSeeder.DemoInstitution).Select(i => i.Id).Single();

    public static string TeacherId(this ApplicationDbContext db) => db.Users.Where(u => u.UserName == "ogretmen").Select(u => u.Id).Single();
}

using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;
using OptikSinav.BLL;
using static OptikSinav.Tests.RoleSeparationTests;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>Her kurumun yöneticisi ayrıdır: kurumunu ilk girişte seçer, yalnızca onun kullanıcılarını, derslerini ve kayıtlarını görür.</summary>
public class InstitutionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Key = "BDACEABDCECABEDDEBAC";
    private readonly StudentTestHost _host = new(factory);

    private Task<int> AddInstitutionAsync(string name) => _host.DbAsync(async db =>
    {
        var institution = new Institution { Name = name };
        db.Institutions.Add(institution);
        await db.SaveChangesAsync();
        return institution.Id;
    });

    private Task<int> AddCourseAsync(string code, int institutionId, string? teacherId, string? department = null) => _host.DbAsync(async db =>
    {
        var university = await db.Institutions.Where(i => i.Id == institutionId).Select(i => i.Name).SingleAsync();
        var course = new Course
        {
            Code = code, Name = "Deneme", Term = "2026-2027 Güz", InstitutionId = institutionId, Department = department is null ? null : new Department { University = university, Name = department },
            Assignments = teacherId is null ? [] : [new CourseAssignment { UserId = teacherId }]
        };
        db.Courses.Add(course);
        await db.SaveChangesAsync();
        return course.Id;
    });

    /// <summary>Demo yöneticinin formdan açtığı, kurumunu henüz seçmemiş yönetici hesabı; girişi yapılmış.</summary>
    private async Task<(HttpClient Http, string Id, string Name, string Secret)> NewAdminAsync()
    {
        var name = "kurum-" + Guid.NewGuid().ToString("N")[..8];
        var temporary = await Secrets.TemporaryAsync(await PostUserAsync(await _host.LoginAsync("yonetici"), "/Users/Create", UserFields(name, AppRoles.Yonetici)));
        var (http, _) = await _host.SignInAsync(name, temporary);
        var secret = await Secrets.ChooseOwnAsync(http, temporary); // önce şifre, sonra kurum
        return (http, await _host.DbAsync(db => db.Users.Where(u => u.UserName == name).Select(u => u.Id).SingleAsync()), name, secret);
    }

    private static Task<HttpResponseMessage> ChooseAsync(HttpClient http, string name) => PostAsync(http, "/Institution", "/Institution/Choose", new() { ["name"] = name });

    [Fact]
    public async Task Admin_sees_only_the_own_institution()
    {
        // Başka kurum: öğretim elemanı, ders, sınav, öğrenci hesabı ve işlem kaydı
        var otherId = await AddInstitutionAsync("Yabancı Üniversite");
        var (teacherId, teacher, _) = await _host.AddUserAsync(AppRoles.OgretimElemani, institutionId: otherId);
        var (studentId, student, _) = await _host.AddUserAsync(AppRoles.Ogrenci, institutionId: otherId);
        var courseId = await AddCourseAsync("YABAN1", otherId, teacherId);
        var assignmentId = await _host.DbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == studentId)).Student = new Student { StudentNumber = "3601", FullName = "Yabancı Öğrenci", InstitutionId = otherId };
            db.Exams.Add(new Exam { CourseId = courseId, CreatedById = teacherId, Title = "Yabancı Sınav", ExamDate = DateTime.Today });
            db.AuditLogs.Add(new AuditLog { Action = "YabanciIslem", EntityName = "Course", EntityId = $"{courseId}", UserName = teacher, InstitutionId = otherId });
            await db.SaveChangesAsync();
            return await db.CourseAssignments.Where(a => a.CourseId == courseId).Select(a => a.Id).SingleAsync();
        });
        var own = await _host.AddCourseAsync("YERLI1");
        var admin = await _host.LoginAsync("yonetici");

        foreach (var url in new[] { "/", "/Users", "/Users?students=true", "/Users/Create", "/Courses", "/Courses/Create", $"/Courses/Details/{own}", "/AuditLogs", "/AuditLogs?q=Yabanci", "/Handover", "/Institution" })
        {
            var page = await PageAsync(admin, url);
            foreach (var secret in new[] { teacher, student, "YABAN1", "Yabancı Öğrenci", "YabanciIslem</code>", "Yabancı Üniversite" }) Assert.DoesNotContain(secret, page);
        }
        foreach (var url in new[] { $"/Users/Edit/{teacherId}", $"/Users/Edit/{studentId}", $"/Courses/Details/{courseId}", $"/Courses/Edit/{courseId}" })
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(url)).StatusCode);

        // Numarası bilinse de değiştirilemez; başka kurumun öğretim elemanı kendi dersine, kendi hesabı başka kurumun dersine atanamaz
        var fields = UserFields(teacher, AppRoles.Yonetici);
        foreach (var url in new[] { $"/Users/Edit/{teacherId}", $"/Courses/Edit/{courseId}", $"/Courses/Delete/{courseId}", $"/Courses/Unassign/{courseId}?assignmentId={assignmentId}", $"/Courses/Unassign/{own}?assignmentId={assignmentId}" })
            Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, "/Courses/Create", url, fields)).StatusCode);
        var ownTeacher = await _host.DbAsync(db => Task.FromResult(db.TeacherId()));
        foreach (var (course, user) in new[] { (own, teacherId), (courseId, ownTeacher) })
            Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, "/Courses/Create", $"/Courses/Assign/{course}", new() { ["userId"] = user })).StatusCode);
        var refused = await PostAsync(admin, "/Courses/Create", "/Courses/Create", new() { ["Code"] = "YABAN2", ["Name"] = "Deneme", ["Term"] = "2026-2027 Güz", ["TeacherId"] = teacherId });
        Assert.Contains("Listeden bir öğretim elemanı seçin", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        var (staffId, staff, _) = await _host.AddUserAsync(AppRoles.OgretimElemani);
        await PostUserAsync(admin, $"/Users/Edit/{staffId}", UserFields(staff, AppRoles.OgretimElemani), own, courseId);
        Assert.Equal([own], await _host.DbAsync(db => db.CourseAssignments.Where(a => a.UserId == staffId).Select(a => a.CourseId).ToListAsync()));
        Assert.Equal([teacherId], await _host.DbAsync(db => db.CourseAssignments.Where(a => a.CourseId == courseId).Select(a => a.UserId).ToListAsync()));

        // Yeni hesaplar ve dersler yöneticinin kurumuna girer
        var demo = await _host.DbAsync(db => Task.FromResult(db.DemoInstitutionId()));
        var name = "yeni-" + Guid.NewGuid().ToString("N")[..8];
        await PostUserAsync(admin, "/Users/Create", UserFields(name, AppRoles.OgretimElemani), own);
        Assert.Equal(demo, await _host.DbAsync(db => db.Users.Where(u => u.UserName == name).Select(u => u.InstitutionId).SingleAsync()));
    }

    [Fact]
    public async Task New_admin_chooses_the_institution_on_the_first_login()
    {
        var (http, id, name, secret) = await NewAdminAsync();
        var creator = await _host.LoginAsync("yonetici");
        Assert.Contains("Kurumunu seçmedi", await PageAsync(creator, "/Users"));

        // Seçmeden hiçbir yönetim sayfası açılmaz; kendi hesabı açılır
        foreach (var url in new[] { "/", "/Users", "/Users/Create", $"/Users/Edit/{id}", "/Courses", "/Courses/Create", "/AuditLogs", "/Handover" })
            Assert.Equal("/Institution", (await http.GetAsync(url)).Headers.Location?.ToString());

        Assert.Equal("/Institution", (await PostAsync(http, "/Institution", "/Users/Create", UserFields("sizinti", AppRoles.Yonetici))).Headers.Location?.ToString());
        Assert.False(await _host.DbAsync(db => db.Users.AnyAsync(u => u.UserName == "sizinti")));
        await PageAsync(http, "/Account");
        var page = await PageAsync(http, "/Institution");
        Assert.Contains("Kurumunuzu seçin", page);
        Assert.Contains("Ege Üniversitesi", page);
        Assert.Matches("(?s)label=\"Sistemde kayıtlı kurumlar\">.*Demo Üniversitesi.*label=\"Tüm üniversiteler\"", page);
        Assert.DoesNotContain("href=\"/Users\"", page);
        var api = factory.NewClient();
        await api.LoginAsync(name, secret);
        Assert.True((await api.GetMeAsync()).Menu!.Users);

        await ChooseAsync(http, " ");
        Assert.Contains("Kurumunuzu listeden seçin", await PageAsync(http, "/Institution"));

        // Listede olmayan kurum: boş başlar, hesabı açan kurumla ilgisi kalmaz
        Assert.Equal("/", (await ChooseAsync(http, "  Deneme   Kurumu ")).Headers.Location?.ToString());
        Assert.Contains("Deneme Kurumu", await PageAsync(http, "/"));
        foreach (var url in new[] { "/Users", "/Courses", "/AuditLogs" }) Assert.DoesNotContain("ogretmen", await PageAsync(http, url));
        Assert.DoesNotContain("BIL101", await PageAsync(http, "/Courses"));
        Assert.DoesNotContain(name, await PageAsync(creator, "/Users"));
        Assert.Equal(HttpStatusCode.NotFound, (await creator.GetAsync($"/Users/Edit/{id}")).StatusCode);

        // Yanlış seçtiyse, kurum boşken yeniden seçer
        Assert.Contains("Başka Kurum Seç", await PageAsync(http, "/Institution"));
        await PostAsync(http, "/Institution", "/Institution/Leave", []);
        Assert.Equal("/Institution", (await http.GetAsync("/")).Headers.Location?.ToString());
        Assert.False(await _host.DbAsync(db => db.Institutions.AnyAsync(i => i.Name == "Deneme Kurumu")));
        await ChooseAsync(http, "Deneme Kurumu");

        // Ders eklerken üniversite sorulmaz
        var saved = await PostAsync(http, "/Courses/Create", "/Courses/Create", new() { ["Code"] = "KRM1", ["Name"] = "Deneme", ["Term"] = "2026-2027 Güz", ["Department"] = "Fizik" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var (institutionId, university) = await _host.DbAsync(async db => { var c = await db.Courses.Include(c => c.Department).SingleAsync(c => c.Code == "KRM1"); return (c.InstitutionId, c.Department!.University); });
        Assert.Equal((await _host.DbAsync(db => db.Users.Where(u => u.Id == id).Select(u => u.InstitutionId).SingleAsync()), "Deneme Kurumu"), (institutionId, university));
        Assert.DoesNotContain("KRM1", await PageAsync(creator, "/Courses"));
        Assert.DoesNotContain("Başka Kurum Seç", await PageAsync(http, "/Institution"));
        await PostAsync(http, "/Institution", "/Institution/Leave", []); // artık boş değil: kabul edilmez
        Assert.Contains("KRM1", await PageAsync(http, "/Courses"));
    }

    [Fact]
    public async Task Institution_with_an_admin_is_joined_only_with_approval()
    {
        var admin = await _host.LoginAsync("yonetici");
        var stranger = (await _host.SignInNewAsync(AppRoles.Yonetici, institutionId: await AddInstitutionAsync("Onay Kurumu"))).Http;
        var (http, id, name, _) = await NewAdminAsync();
        Task<int?> InstitutionOfAsync() => _host.DbAsync(db => db.Users.Where(u => u.Id == id).Select(u => u.InstitutionId).SingleAsync());
        Task<HttpResponseMessage> DecideAsync(HttpClient by, bool approve) => PostAsync(by, "/Courses/Create", "/Institution/Decide", new() { ["userId"] = id, ["approve"] = approve ? "true" : "false" });

        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(admin, true)).StatusCode); // istemeyen yönetici eklenemez
        Assert.Equal("/Institution", (await ChooseAsync(http, "demo  üniversitesi")).Headers.Location?.ToString());
        Assert.Contains("Onay bekleniyor", await PageAsync(http, "/Institution"));
        Assert.Equal("/Institution", (await http.GetAsync("/Users")).Headers.Location?.ToString());
        Assert.Null(await InstitutionOfAsync());

        // İstek yalnızca o kurumun yöneticisine görünür; yalnızca o karar verir
        Assert.Contains($"Deneme {name}</strong> kurumunuza yönetici olarak katılmak istiyor", await PageAsync(admin, "/"));
        Assert.DoesNotContain(name, await PageAsync(stranger, "/"));
        Assert.DoesNotContain(name, await PageAsync(stranger, "/Institution"));
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(stranger, true)).StatusCode);

        await DecideAsync(admin, false);
        Assert.Null(await InstitutionOfAsync());
        Assert.Contains("Kurumunuzu seçin", await PageAsync(http, "/Institution"));

        await ChooseAsync(http, "Demo Üniversitesi");
        await PostAsync(http, "/Institution", "/Institution/CancelRequest", []);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(admin, true)).StatusCode);

        await ChooseAsync(http, "Demo Üniversitesi");
        Assert.Equal(HttpStatusCode.Redirect, (await DecideAsync(admin, true)).StatusCode);
        Assert.Contains("ogretmen", await PageAsync(http, "/Users"));
        Assert.Contains("KurumaKatilmaOnaylandi", await PageAsync(admin, "/AuditLogs"));
    }

    [Fact]
    public async Task Renaming_the_institution_changes_new_exam_names_only()
    {
        var id = await AddInstitutionAsync("Yanliş Yazılmış");
        var teacher = await _host.SignInNewAsync(AppRoles.OgretimElemani, institutionId: id);
        var courseId = await AddCourseAsync("ADKUR1", id, teacher.Id, "Kimya");
        var admin = (await _host.SignInNewAsync(AppRoles.Yonetici, institutionId: id)).Http;
        Task<string> TitleAsync() => teacher.Http.GetStringAsync($"/Exams/PreviewTitle?courseId={courseId}&examType=Final");
        Task<HttpResponseMessage> RenameAsync(string name) => PostAsync(admin, "/Institution", "/Institution/Rename", new() { ["name"] = name });

        Assert.StartsWith("Yanliş Yazılmış, Kimya Bölümü", await TitleAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(teacher.Http, "/Exams/Create", "/Exams/Create", ExamFields(courseId))).StatusCode);

        // Başka kurumun adı alınamaz: onun derslerine veya adına el konmuş olurdu
        await RenameAsync("demo üniversitesi");
        Assert.Contains("başka bir kurum kayıtlı", await PageAsync(admin, "/Institution"));

        await RenameAsync("Doğru Yazılmış");
        Assert.StartsWith("Doğru Yazılmış, Kimya Bölümü", await TitleAsync());
        Assert.Equal("Doğru Yazılmış", await _host.DbAsync(db => db.Courses.Where(c => c.Id == courseId).Select(c => c.Department!.University).SingleAsync()));
        Assert.StartsWith("Yanliş Yazılmış", await _host.DbAsync(db => db.Exams.Where(e => e.CourseId == courseId).Select(e => e.Title).SingleAsync()));
    }

    [Fact]
    public async Task Same_student_number_may_exist_in_two_institutions()
    {
        var here = await _host.AddCourseAsync("NUMARA1", "ogretmen");
        var owner = await _host.LoginAsync("ogretmen");
        var id = await AddInstitutionAsync("Numara Kurumu");
        var teacher = await _host.SignInNewAsync(AppRoles.OgretimElemani, institutionId: id);
        var there = await AddCourseAsync("NUMARA2", id, teacher.Id);
        async Task<string> FillAsync(HttpClient http, int courseId, string name)
        {
            var list = $"/Students/Index/{courseId}";
            await PostAsync(http, list, $"/Students/Add/{courseId}", new() { ["Number"] = "3701", ["FullName"] = name, ["Section"] = "" });
            return WebUtility.HtmlDecode(await (await PostAsync(http, list, $"/Students/OpenAccounts/{courseId}", [])).Content.ReadAsStringAsync());
        }

        Assert.Contains("<td>3701</td>", await FillAsync(owner, here, "Ali Ak"));
        // Numara başka kurumda kayıtlı: ne adı görünür ne de hesabı paylaşılır
        var passwords = await FillAsync(teacher.Http, there, "Can Cam");
        Assert.Contains($"<td>3701-{id}</td>", passwords);
        Assert.DoesNotContain("Ali Ak", passwords);
        Assert.Contains($"kullanıcı adı: 3701-{id}", await PageAsync(teacher.Http, $"/Students/Index/{there}"));

        // Kâğıttaki numaradan bulunan ad da kurumun kendi öğrencisidir
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var processing = scope.ServiceProvider.GetRequiredService<ExamProcessingService>();
        foreach (var (courseId, by, expected) in new[] { (here, db.TeacherId(), "Ali Ak"), (there, teacher.Id, "Can Cam") })
        {
            var exam = new Exam { CourseId = courseId, CreatedById = by, Title = "Numara", ExamDate = DateTime.Today, Status = ExamStatus.AnahtarBekleniyor };
            db.Exams.Add(exam);
            await db.SaveChangesAsync();
            await processing.ScanAnswerKeyAsync(exam, Key, ScanSource.ManuelGiris, null, null);
            await processing.ApproveAnswerKeyAsync(exam, null);
            await processing.ScanPaperAsync(exam, "3701", null, Key, ScanSource.ManuelGiris, null, null);
            var paper = await db.StudentExamPapers.Include(p => p.Student).SingleAsync(p => p.ExamId == exam.Id);
            Assert.Equal((expected, expected), (paper.ReadStudentName, paper.Student?.FullName));
        }
    }
}

/// <summary>Dersten ayrılan öğretim elemanının sınavlarını yönetici, içeriğini görmeden başkasına devreder.</summary>
public class HandoverTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly StudentTestHost _host = new(factory);

    [Fact]
    public async Task Exams_topics_and_students_of_a_former_teacher_are_handed_over()
    {
        var examId = await CreateReadExamAsync(factory, "DEVIR1", [("3801", "Ali Ak", "BDACEABDCECABEDDEBAC")]);
        var courseId = await _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CourseId).SingleAsync());
        var former = await _host.SignInNewAsync(AppRoles.OgretimElemani, [courseId]);
        var next = await _host.SignInNewAsync(AppRoles.OgretimElemani);
        var foreign = await _host.DbAsync(async db => { var i = new Institution { Name = "Devir Kurumu" }; db.Institutions.Add(i); await db.SaveChangesAsync(); return i.Id; });
        var (foreignTeacher, _, _) = await _host.AddUserAsync(AppRoles.OgretimElemani, institutionId: foreign);
        await _host.DbAsync(async db =>
        {
            var exam = await db.Exams.SingleAsync(e => e.Id == examId);
            (exam.CreatedById, exam.Title) = (former.Id, "Görünmeyen Başlık");
            CourseTopic Topic(string name, string owner) => db.CourseTopics.Add(new CourseTopic { CourseId = courseId, OwnerId = owner, Name = name }).Entity;
            var (limit, turev, _) = (Topic("Limit", former.Id), Topic("Türev", former.Id), Topic("LİMİT", next.Id));
            db.ExamQuestionTopics.AddRange(new() { ExamId = examId, QuestionNumber = 1, Topic = limit }, new() { ExamId = examId, QuestionNumber = 2, Topic = turev });
            var ali = await db.Students.SingleAsync(s => s.StudentNumber == "3801");
            var banu = new Student { StudentNumber = "3802", FullName = "Banu Boz", InstitutionId = db.DemoInstitutionId() };
            db.CourseStudents.AddRange(new() { CourseId = courseId, OwnerId = former.Id, Student = ali, Section = "A" }, new() { CourseId = courseId, OwnerId = former.Id, Student = banu }, new() { CourseId = courseId, OwnerId = next.Id, Student = ali });
            return await db.SaveChangesAsync();
        });
        var admin = await _host.LoginAsync("yonetici");
        Task<HttpResponseMessage> TransferAsync(int course, string owner, string teacher) =>
            PostAsync(admin, "/Courses/Create", "/Handover", new() { ["courseId"] = $"{course}", ["ownerId"] = owner, ["teacherId"] = teacher });
        Task<string?> OwnerAsync() => _host.DbAsync(db => db.Exams.Where(e => e.Id == examId).Select(e => e.CreatedById).SingleAsync());

        // Görevi süren öğretim elemanının sınavları listede yoktur ve elinden alınamaz
        Assert.DoesNotContain($"Hazırlayan: Deneme {former.UserName}", await PageAsync(admin, "/Handover"));
        await TransferAsync(courseId, former.Id, next.Id);
        Assert.Equal(former.Id, await OwnerAsync());

        var assignmentId = await _host.DbAsync(db => db.CourseAssignments.Where(a => a.CourseId == courseId && a.UserId == former.Id).Select(a => a.Id).SingleAsync());
        await PostAsync(admin, $"/Courses/Details/{courseId}", $"/Courses/Unassign/{courseId}?assignmentId={assignmentId}", []);
        Assert.Equal(HttpStatusCode.NotFound, (await former.Http.GetAsync($"/Exams/Details/{examId}")).StatusCode);
        var panel = await PageAsync(admin, "/");
        Assert.Contains("Bu derste hazırladığı 1 sınavı artık hiçbir öğretim elemanı açamaz", panel);
        Assert.Contains("1 sınavı şu an hiçbir öğretim elemanı açamıyor", panel);

        // Yönetici yalnızca sayıları görür
        var page = await PageAsync(admin, "/Handover");
        Assert.Contains("1 sınav, 2 konu, listede 2 öğrenci", page);
        Assert.Contains($"Hazırlayan: Deneme {former.UserName} (bu derse atanmış değil)", page);
        foreach (var hidden in new[] { "Görünmeyen Başlık", "/Exams/", "Ali Ak", "Türev", foreignTeacher }) Assert.DoesNotContain(hidden, page);

        await TransferAsync(courseId, former.Id, "");
        Assert.Equal(HttpStatusCode.NotFound, (await TransferAsync(courseId, former.Id, foreignTeacher)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await TransferAsync(courseId + 1000, former.Id, next.Id)).StatusCode);
        Assert.Equal(former.Id, await OwnerAsync());

        Assert.Equal("/Handover", (await TransferAsync(courseId, former.Id, next.Id)).Headers.Location?.ToString());
        Assert.Equal(next.Id, await OwnerAsync());
        Assert.Contains("Görünmeyen Başlık", await PageAsync(next.Http, $"/Exams/Details/{examId}")); // derse de atandı
        Assert.DoesNotContain($"Hazırlayan: Deneme {former.UserName}", await PageAsync(admin, "/Handover"));
        Assert.Contains("SinavlarDevredildi", await PageAsync(admin, "/AuditLogs"));

        // Aynı adlı konu ve aynı öğrenci yinelenmez; sorular ve şube korunur
        var (topics, rows) = await _host.DbAsync(async db => (
            await db.ExamQuestionTopics.Where(q => q.ExamId == examId).OrderBy(q => q.QuestionNumber).Select(q => q.Topic.Name + "|" + (q.Topic.OwnerId == next.Id)).ToListAsync(),
            await db.CourseStudents.Where(s => s.CourseId == courseId).OrderBy(s => s.Student.StudentNumber).Select(s => s.Student.StudentNumber + "|" + s.Section + "|" + (s.OwnerId == next.Id)).ToListAsync()));
        Assert.Equal(["LİMİT|1", "Türev|1"], topics);
        Assert.Equal(["3801|A|1", "3802||1"], rows);
        Assert.Equal(2, await _host.DbAsync(db => db.CourseTopics.CountAsync(t => t.CourseId == courseId)));

        // Eski öğretim elemanı derse yeniden atansa da devredilen sınavı görmez
        await _host.DbAsync(async db => { db.CourseAssignments.Add(new CourseAssignment { CourseId = courseId, UserId = former.Id }); return await db.SaveChangesAsync(); });
        Assert.Equal(HttpStatusCode.NotFound, (await former.Http.GetAsync($"/Exams/Details/{examId}")).StatusCode);
    }
}

/// <summary>0.15 ve öncesinden kalan veritabanı: kayıtlar kurumlara yerleşir, hiçbir kayıt kaybolmaz.</summary>
public class InstitutionUpgradeTests
{
    private sealed class OldDatabase : IDisposable
    {
        private readonly SqliteConnection _db;

        public OldDatabase(DesktopFactory factory)
        {
            Directory.CreateDirectory(factory.Folder);
            using (var db = new SqliteDbContext(new DbContextOptionsBuilder<SqliteDbContext>().UseSqlite($"Data Source={factory.Database};Pooling=False").Options))
            {
                var all = db.Database.GetMigrations().ToList();
                db.GetService<IMigrator>().Migrate(all[all.FindIndex(m => m.EndsWith("_KurumVeSahiplik")) - 1]);
            }
            _db = new SqliteConnection($"Data Source={factory.Database};Pooling=False");
            _db.Open();
            foreach (var role in AppRoles.All) Add("AspNetRoles", ("Id", role), ("Name", role), ("NormalizedName", role.ToUpperInvariant()));
        }

        /// <summary>Satır ekler; verilmeyen zorunlu sütunlar boş değerle doldurulur.</summary>
        public void Add(string table, params (string Column, object Value)[] values)
        {
            var all = values.ToDictionary(v => v.Column, v => v.Value);
            using (var info = _db.CreateCommand())
            {
                info.CommandText = $"select name, type from pragma_table_info('{table}') where \"notnull\" = 1 and pk = 0 and dflt_value is null";
                using var reader = info.ExecuteReader();
                while (reader.Read())
                    all.TryAdd(reader.GetString(0), reader.GetString(1) != "TEXT" ? 0 : reader.GetString(0).EndsWith("At") || reader.GetString(0).EndsWith("Date") ? "2026-01-01 00:00:00" : "");
            }
            using var insert = _db.CreateCommand();
            insert.CommandText = $"insert into \"{table}\" ({string.Join(",", all.Keys.Select(k => $"\"{k}\""))}) values ({string.Join(",", all.Keys.Select((_, i) => "$p" + i))})";
            foreach (var (value, i) in all.Values.Select((v, i) => (v, i))) insert.Parameters.AddWithValue("$p" + i, value);
            insert.ExecuteNonQuery();
        }

        public void AddUser(string id, string role, params (string, object)[] more)
        {
            Add("AspNetUsers", [("Id", id), ("UserName", id), ("NormalizedUserName", id.ToUpperInvariant()), ("FullName", id), ("IsActive", 1), .. more]);
            Add("AspNetUserRoles", ("UserId", id), ("RoleId", role));
        }

        public void Dispose() => _db.Dispose();
    }

    [Fact]
    public async Task Old_records_are_placed_by_the_university_of_their_course()
    {
        await using var factory = new DesktopFactory();
        using (var old = new OldDatabase(factory))
        {
            foreach (var (id, number) in new[] { (1, "1"), (2, "2"), (3, "3") }) old.Add("Students", ("Id", id), ("StudentNumber", number), ("FullName", "Öğrenci " + number));
            old.AddUser("yonetici", AppRoles.Yonetici);
            old.AddUser("ege1", AppRoles.OgretimElemani);
            old.AddUser("ege2", AppRoles.OgretimElemani);
            old.AddUser("ankara", AppRoles.OgretimElemani);
            old.AddUser("ogrenci", AppRoles.Ogrenci, ("StudentId", 2));
            foreach (var (id, university, name) in new[] { (1, "Ege Üniversitesi", "Fizik"), (2, "EGE üniversitesi", "Kimya"), (3, "Ankara Üniversitesi", "Hukuk") }) old.Add("Departments", ("Id", id), ("University", university), ("Name", name));
            foreach (var id in new[] { 1, 2, 3 }) old.Add("Courses", ("Id", id), ("Code", "D" + id), ("Term", "Güz"), ("DepartmentId", id));
            old.Add("Courses", ("Id", 4), ("Code", "BOLUMSUZ"), ("Term", "Güz"));
            foreach (var (course, user) in new[] { (1, "ege1"), (2, "ege1"), (2, "ege2"), (3, "ankara") }) old.Add("CourseAssignments", ("CourseId", course), ("UserId", user));
            old.Add("FormTemplates", ("Id", 1), ("Name", "Şablon"), ("CreatedById", "yonetici"), ("IsActive", 1));
            old.Add("Exams", ("Id", 1), ("CourseId", 1), ("Title", "Bir"), ("CreatedById", "yonetici"));
            old.Add("Exams", ("Id", 2), ("CourseId", 3), ("Title", "İki"), ("CreatedById", "ankara"), ("FormTemplateId", 1));
            old.Add("StudentExamPapers", ("ExamId", 1), ("StudentId", 1));
            old.Add("StudentExamPapers", ("ExamId", 2), ("StudentId", 2));
            foreach (var (id, course) in new[] { (1, 1), (2, 1), (3, 2) }) old.Add("CourseTopics", ("Id", id), ("CourseId", course), ("Name", "Konu " + id));
            old.Add("ExamQuestionTopics", ("ExamId", 1), ("QuestionNumber", 1), ("TopicId", 1));
            foreach (var course in new[] { 1, 2 }) old.Add("CourseStudents", ("CourseId", course), ("StudentId", 1));
            foreach (var (user, action) in new[] { ("ege1", "EgeIslemi"), ("ankara", "AnkaraIslemi") }) old.Add("AuditLogs", ("UserId", user), ("UserName", user), ("Action", action), ("EntityName", "Exam"));
        }

        factory.CreateClient().Dispose(); // sunucu açılır, veritabanını günceller ve kayıtları yerleştirir

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var institutions = await db.Institutions.OrderBy(i => i.Id).ToListAsync();
        Assert.Equal(["Ege Üniversitesi", "Ankara Üniversitesi"], institutions.Select(i => i.Name)); // harf farkı ayrı kurum yapmaz
        var (ege, ankara) = (institutions[0].Id, institutions[1].Id);
        Assert.Equal([ege, ege, ankara, ege], await db.Courses.OrderBy(c => c.Id).Select(c => c.InstitutionId!.Value).ToListAsync());
        Assert.Equal([ege, ankara, ege], await db.Students.OrderBy(s => s.Id).Select(s => s.InstitutionId!.Value).ToListAsync());
        Assert.Equal(ankara, await db.FormTemplates.Select(t => t.InstitutionId).SingleAsync());
        var users = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id);
        Assert.Equal((null, ege), (users["yonetici"].InstitutionId, users["yonetici"].HostInstitutionId)); // kurumunu ilk girişte seçer
        Assert.Equal([ege, ege, ankara, ankara], new[] { "ege1", "ege2", "ankara", "ogrenci" }.Select(u => users[u].InstitutionId!.Value));
        Assert.Equal(["yonetici", "ege1", null], await db.CourseTopics.OrderBy(t => t.Id).Select(t => t.OwnerId).ToListAsync());
        Assert.Equal(["ege1", null], await db.CourseStudents.OrderBy(s => s.CourseId).Select(s => s.OwnerId).ToListAsync());
        Assert.Equal([ege, ankara], await db.AuditLogs.OrderBy(l => l.Id).Select(l => l.InstitutionId!.Value).ToListAsync());
        Assert.Equal(["yonetici", "ankara"], await db.Exams.OrderBy(e => e.Id).Select(e => e.CreatedById).ToListAsync());

        // Yöneticisi olmayan kurum onay beklemeden seçilir; kendi eski sınavları devredilmeyi bekler
        var admin = await db.Users.SingleAsync(u => u.Id == "yonetici");
        Assert.Equal(ResultKind.Success, (await scope.ServiceProvider.GetRequiredService<InstitutionService>().ChooseAsync(admin, "ege üniversitesi")).Kind);
        Assert.Equal(ege, admin.InstitutionId);
        var waiting = Assert.Single(await scope.ServiceProvider.GetRequiredService<HandoverService>().WaitingAsync(new(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, "yonetici"), new(System.Security.Claims.ClaimTypes.Role, AppRoles.Yonetici)], "test"))));
        Assert.Equal((1, "yonetici", "öğretim elemanı değil", 1, 1), (waiting.CourseId, waiting.OwnerId, waiting.Reason, waiting.ExamCount, waiting.TopicCount));

        // İkinci açılış hiçbir şeyi yeniden dağıtmaz
        await InstitutionBackfill.RunAsync(db, NullLogger.Instance);
        Assert.Equal(2, await db.Institutions.CountAsync());
    }

    [Fact]
    public async Task Without_any_university_the_first_admin_decides()
    {
        await using var factory = new DesktopFactory();
        using (var old = new OldDatabase(factory))
        {
            old.AddUser("yonetici", AppRoles.Yonetici);
            old.AddUser("hoca", AppRoles.OgretimElemani);
            old.Add("Courses", ("Id", 1), ("Code", "D1"), ("Term", "Güz"));
            old.Add("Students", ("Id", 1), ("StudentNumber", "1"), ("FullName", "Öğrenci"));
            old.Add("AuditLogs", ("UserId", "hoca"), ("Action", "EskiIslem"), ("EntityName", "Exam"));
        }
        factory.CreateClient().Dispose();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await db.Institutions.ToListAsync());
        var result = await scope.ServiceProvider.GetRequiredService<InstitutionService>().ChooseAsync(await db.Users.SingleAsync(u => u.Id == "yonetici"), "Ege Üniversitesi");
        Assert.Equal(ResultKind.Success, result.Kind);
        var id = (await db.Institutions.SingleAsync()).Id;
        Assert.Equal([id, id, id, id, id], new[]
        {
            await db.Courses.Select(c => c.InstitutionId).SingleAsync(), await db.Students.Select(s => s.InstitutionId).SingleAsync(), await db.AuditLogs.Where(l => l.Action == "EskiIslem").Select(l => l.InstitutionId).SingleAsync(),
            await db.Users.AsNoTracking().Where(u => u.Id == "hoca").Select(u => u.InstitutionId).SingleAsync(), await db.Users.AsNoTracking().Where(u => u.Id == "yonetici").Select(u => u.InstitutionId).SingleAsync()
        }.Select(v => v!.Value));
    }
}

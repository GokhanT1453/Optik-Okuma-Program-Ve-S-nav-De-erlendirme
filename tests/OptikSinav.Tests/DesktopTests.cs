using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Helpers;
using OptikSinav.Desktop;
using OptikSinav.DAL;
using OptikSinav.BLL;
using OptikSinav.UI.Hosting;

namespace OptikSinav.Tests;

/// <summary>Sunucuyu masaüstü uygulamasının başlattığı gibi ("Desktop" ortamı) geçici bir veri klasöründe açar.</summary>
public sealed class DesktopFactory : WebApplicationFactory<Program>
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "optiksinav-desktop-" + Guid.NewGuid().ToString("N"));
    public string Database => Path.Combine(Folder, "optiksinav.db");

    /// <summary>İsteğin geldiği adres: varsayılan olarak bu bilgisayar.</summary>
    public IPAddress Caller { get; set; } = IPAddress.Loopback;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Folder);
        builder.UseEnvironment(DesktopHost.EnvironmentName);
        builder.UseSetting("ConnectionStrings:Sqlite", $"Data Source={Database};Pooling=False");
        builder.UseSetting("ScanStorage:Path", Path.Combine(Folder, "App_Data", "scans"));
        builder.UseSetting("TemplateStorage:Path", Path.Combine(Folder, "App_Data", "templates"));
        builder.UseSetting("FormTemplateStorage:Path", Path.Combine(Folder, "App_Data", "form-templates"));
        builder.ConfigureServices(s => s.AddSingleton<IStartupFilter>(new CallerFilter(this)));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
    }

    /// <summary>Bellekteki test sunucusunda isteğin adresi yoktur; gerçek sunucudaki gibi doldurulur.</summary>
    private sealed class CallerFilter(DesktopFactory factory) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, following) => { http.Connection.RemoteIpAddress = factory.Caller; return following(http); });
            next(app);
        };
    }
}

/// <summary>Masaüstü uygulamasının sunucu tarafı: ilk yönetici hesabı, demo verisi olmaması, güncelleme öncesi yedek.</summary>
public class DesktopServerTests
{
    private static HttpClient Browser(DesktopFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static async Task<HttpResponseMessage> SetupAsync(HttpClient http, string page, string password, string repeat)
    {
        var html = await http.GetStringAsync(page);
        return await http.PostAsync("/Setup", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value,
            ["FullName"] = "Deneme Yöneticisi", ["UserName"] = "deneme", ["Email"] = "deneme@example.com",
            ["Password"] = password, ["ConfirmPassword"] = repeat
        }));
    }

    [Fact]
    public async Task First_launch_creates_the_administrator_and_no_demo_data()
    {
        await using var factory = new DesktopFactory();
        var password = Secrets.New();
        var http = Browser(factory);

        // Hiç kullanıcı yokken giriş sayfası kuruluma yönlendirir; https'e yönlendirme yoktur
        var login = await http.GetAsync("/Account/Login");
        Assert.Equal("/Setup", login.Headers.Location?.ToString());

        // Ağdaki başka bir cihaz ilk hesabı açamaz
        factory.Caller = IPAddress.Parse("192.168.1.50");
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/Setup")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/Account/Login")).StatusCode);
        factory.Caller = IPAddress.Loopback;

        // Hatalı bilgi hesap açmaz
        var wrong = await SetupAsync(http, "/Setup", password, password + "x");
        Assert.Contains("Şifreler aynı değil", WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync()));
        var weak = await SetupAsync(http, "/Setup", "kisasifre", "kisasifre");
        Assert.Contains("Şifre en az bir", WebUtility.HtmlDecode(await weak.Content.ReadAsStringAsync()));

        var created = await SetupAsync(http, "/Setup", password, password);
        Assert.Equal("/", created.Headers.Location?.ToString());

        // Oturum http üzerinden açıktır; ilk iş kurumunu seçer
        Assert.Equal("/Institution", (await http.GetAsync("/")).Headers.Location?.ToString());
        Assert.Equal("/", (await WebPanelTests.PostAsync(http, "/Institution", "/Institution/Choose", new() { ["name"] = "Ege Üniversitesi" })).Headers.Location?.ToString());
        Assert.Contains("Ege Üniversitesi", await WebPanelTests.PageAsync(http, "/"));
        Assert.Contains("IlkYoneticiOlusturuldu", await WebPanelTests.PageAsync(http, "/AuditLogs")); // seçimden önceki kayıtlar da ilk kurumundur

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal("deneme", (await db.Users.SingleAsync()).UserName);
        Assert.Equal(AppRoles.Yonetici, await db.Roles.Where(r => db.UserRoles.Any(ur => ur.RoleId == r.Id)).Select(r => r.Name).SingleAsync());
        Assert.Empty(await db.Courses.ToListAsync());
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "IlkYoneticiOlusturuldu"));

        // Kullanıcı varken sayfa kapanır
        Assert.Equal(HttpStatusCode.NotFound, (await Browser(factory).GetAsync("/Setup")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Browser(factory).GetAsync("/Account/Login")).StatusCode);
    }

    /// <summary>Deneme paketi (appsettings.Demo.json): hesaplar hazır gelir ama kullanılan bir veritabanına asla eklenmez.</summary>
    [Fact]
    public async Task Demo_package_adds_its_accounts_only_to_an_empty_database()
    {
        var secret = Secrets.New();
        WebApplicationFactory<Program> Demo(DesktopFactory factory) => factory.WithWebHostBuilder(b =>
        {
            foreach (var (i, name, role) in new[] { (0, "ornekyonetici", AppRoles.Yonetici), (1, "ornekogretmen", AppRoles.OgretimElemani) })
            {
                b.UseSetting($"SeedUsers:{i}:UserName", name);
                b.UseSetting($"SeedUsers:{i}:Email", $"{name}@example.com");
                b.UseSetting($"SeedUsers:{i}:FullName", "Örnek Hesap");
                b.UseSetting($"SeedUsers:{i}:Password", secret);
                b.UseSetting($"SeedUsers:{i}:Role", role);
                b.UseSetting($"SeedUsers:{i}:MustChangePassword", "true");
            }
        });
        static async Task<(List<string?> Users, List<string> Courses)> ContentAsync(WebApplicationFactory<Program> factory)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            return (await db.Users.Select(u => u.UserName).Order().ToListAsync(), await db.Courses.Select(c => c.Code).ToListAsync());
        }

        // Boş veritabanı: iki hesap ve öğretim elemanının atandığı demo ders; ilk hesap sayfası açılmaz
        await using (var empty = new DesktopFactory())
        await using (var demo = Demo(empty))
        {
            var (users, courses) = await ContentAsync(demo);
            Assert.Equal(["ornekogretmen", "ornekyonetici"], users);
            Assert.Equal(["BIL101"], courses);
            Assert.Equal(HttpStatusCode.OK, (await demo.CreateClient(new() { AllowAutoRedirect = false }).GetAsync("/Account/Login")).StatusCode);

            // Verilen şifreler geçicidir: ikisi de ilk girişte kendi şifresini belirler
            foreach (var name in users)
            {
                var http = demo.CreateClient(new() { AllowAutoRedirect = false });
                Assert.Equal(HttpStatusCode.Redirect, (await WebPanelTests.PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = name!, ["Password"] = secret })).StatusCode);
                Assert.Equal("/Account#sifre", (await http.GetAsync("/")).Headers.Location?.ToString());
                await Secrets.ChooseOwnAsync(http, secret);
                await WebPanelTests.PageAsync(http, "/");
            }
        }

        // Kendi yöneticisi olan veritabanı: hiçbir şey eklenmez
        await using var used = new DesktopFactory();
        var password = Secrets.New();
        Assert.Equal("/", (await SetupAsync(Browser(used), "/Setup", password, password)).Headers.Location?.ToString());
        await using var later = Demo(used);
        var (kept, added) = await ContentAsync(later);
        Assert.Equal(["deneme"], kept);
        Assert.Empty(added);
    }

    [Fact]
    public async Task Setup_page_does_not_exist_outside_the_desktop_app()
    {
        await using var factory = new ApiFactory();
        Assert.Equal(HttpStatusCode.NotFound, (await factory.CreateClient().GetAsync("/Setup")).StatusCode);
    }

    [Fact]
    public async Task Old_database_is_backed_up_before_it_is_upgraded()
    {
        await using var factory = new DesktopFactory();
        Directory.CreateDirectory(factory.Folder);

        // Bir önceki sürümden kalma veritabanı: son güncellemesi eksik
        string last;
        await using (var db = new SqliteDbContext(new DbContextOptionsBuilder<SqliteDbContext>()
                         .UseSqlite($"Data Source={factory.Database};Pooling=False").Options))
        {
            var all = db.Database.GetMigrations().ToList();
            last = all[^1];
            await db.GetService<IMigrator>().MigrateAsync(all[^2]);
        }

        factory.CreateClient().Dispose(); // sunucu açılır, veritabanını günceller

        var backup = Assert.Single(Directory.GetFiles(Path.Combine(factory.Folder, "yedekler")));
        Assert.DoesNotContain(last, Migrations(backup));
        Assert.Contains(last, Migrations(factory.Database));
    }

    [Fact]
    public async Task New_database_needs_no_backup()
    {
        await using var factory = new DesktopFactory();
        factory.CreateClient().Dispose();
        Assert.True(File.Exists(factory.Database));
        Assert.False(Directory.Exists(Path.Combine(factory.Folder, "yedekler")));
    }

    private static List<string> Migrations(string file)
    {
        using var c = new SqliteConnection($"Data Source={file};Pooling=False");
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "select MigrationId from __EFMigrationsHistory";
        using var r = q.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }
}

/// <summary>Masaüstü uygulamasının veri işlemleri: bulma, kopyalama, yedek alma ve geri yükleme.</summary>
public sealed class DesktopDataTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("optiksinav veri ığüş # ").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    /// <summary>İçinde verilen sayıda sınav ve bir kâğıt fotoğrafı olan veri klasörü (WAL kipinde, sitenin oluşturduğu gibi).</summary>
    private string CreateData(string name, int exams)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp, name)).FullName;
        using var c = Connect(Path.Combine(folder, "optiksinav.db"));
        Run(c, "pragma journal_mode=wal; create table Exams (Id integer primary key)");
        for (var i = 0; i < exams; i++) Run(c, "insert into Exams default values");
        var scans = Directory.CreateDirectory(Path.Combine(folder, "App_Data", "scans", "1"));
        File.WriteAllText(Path.Combine(scans.FullName, "kagit.jpg"), name);
        return folder;
    }

    private static SqliteConnection Connect(string file)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    private static void Run(SqliteConnection c, string sql)
    {
        using var q = c.CreateCommand();
        q.CommandText = sql;
        q.ExecuteNonQuery();
    }

    private static int Exams(DataStore data) => DataStore.Find([data.Root], maxDepth: 0).Single().ExamCount;

    private static string Photo(string folder) => File.ReadAllText(Path.Combine(folder, "App_Data", "scans", "1", "kagit.jpg"));

    [Fact]
    public void Finding_and_copying_leaves_the_source_untouched()
    {
        var source = CreateData("Sınav Sistemi/src/Web", 3);
        CreateData("Sınav Sistemi/src/Web/bin/Debug", 9); // derleme çıktısı aranmaz
        Directory.CreateDirectory(Path.Combine(_temp, "baska"));
        File.WriteAllText(Path.Combine(_temp, "baska", "optiksinav.db"), "bu bir veritabanı değil"); // aynı adlı ilgisiz dosya
        string[] Snapshot() => Directory.GetFiles(source, "*", SearchOption.AllDirectories)
            .Select(f => $"{f} {new FileInfo(f).Length} {File.GetLastWriteTimeUtc(f):O}").Order().ToArray();
        var before = Snapshot();

        var found = Assert.Single(DataStore.Find([_temp]));
        Assert.Equal((source, 3), (found.Folder, found.ExamCount));

        var data = new DataStore(Path.Combine(_temp, "program"));
        Assert.False(data.Exists);
        data.Import(found.DatabasePath);

        Assert.Equal(3, Exams(data));
        Assert.Equal("Sınav Sistemi/src/Web", Photo(data.Root));
        Assert.Equal(before, Snapshot());
        Assert.Empty(Directory.GetDirectories(data.Root, "gecici-*"));
    }

    [Fact]
    public void Copy_includes_changes_that_are_not_yet_in_the_main_file()
    {
        var source = CreateData("acik", 1);
        using var server = Connect(Path.Combine(source, "optiksinav.db")); // site o sırada açık
        Run(server, "insert into Exams default values");
        Assert.True(new FileInfo(Path.Combine(source, "optiksinav.db-wal")).Length > 0);

        var data = new DataStore(Path.Combine(_temp, "program"));
        data.Import(source);
        Assert.Equal(2, Exams(data));
    }

    [Fact]
    public void Backup_can_be_restored_and_replaced_data_is_kept_aside()
    {
        var data = new DataStore(Path.Combine(_temp, "program"));
        data.Import(CreateData("ilk", 2));
        var zip = Path.Combine(_temp, "yedek.zip");
        data.Backup(zip);
        using (var archive = ZipFile.OpenRead(zip))
            Assert.Equal(["App_Data/scans/1/kagit.jpg", "optiksinav.db"], archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));

        data.Import(CreateData("ikinci", 7));
        Assert.Equal((7, "ikinci"), (Exams(data), Photo(data.Root)));

        data.Import(zip);
        Assert.Equal((2, "ilk"), (Exams(data), Photo(data.Root)));

        // Yerine yenisi yüklenen veriler silinmedi (aynı saniyede iki yükleme aynı klasöre düşmemeli)
        var kept = DataStore.Find(Directory.GetDirectories(Path.Combine(data.Root, "onceki")), maxDepth: 0);
        Assert.Equal([2, 7], kept.Select(k => k.ExamCount).Order());
        Assert.Empty(Directory.GetFiles(_temp, "*.tamamlanmadi"));
    }

    [Fact]
    public void Wrong_choice_does_not_touch_current_data()
    {
        var data = new DataStore(Path.Combine(_temp, "program"));
        data.Import(CreateData("ilk", 2));
        var empty = Directory.CreateDirectory(Path.Combine(_temp, "bos")).FullName;
        var broken = Path.Combine(_temp, "bozuk.zip");
        File.WriteAllText(broken, "zip değil");

        Assert.Contains("bulunamadı", Assert.Throws<DataStoreException>(() => data.Import(empty)).Message);
        Assert.Contains("bozuk", Assert.Throws<DataStoreException>(() => data.Import(broken)).Message);
        Assert.Equal((2, "ilk"), (Exams(data), Photo(data.Root)));
        Assert.False(Directory.Exists(Path.Combine(data.Root, "onceki")));
        Assert.Empty(Directory.GetDirectories(data.Root, "gecici-*"));
    }

    [Fact]
    public void Settings_are_remembered_and_a_broken_file_is_ignored()
    {
        var settings = AppSettings.Load(_temp);
        Assert.Equal((AppSettings.DefaultPort, false), (settings.Port, settings.PhoneAccess)); // ağa kapalı başlar
        Assert.Equal((AppSettings.DemoPort, false), (AppSettings.Load(_temp, AppSettings.DemoPort).Port, AppSettings.Load(_temp, AppSettings.DemoPort).PhoneAccess));
        settings.PhoneAccess = true;
        settings.Save();
        Assert.True(AppSettings.Load(_temp).PhoneAccess);

        File.WriteAllText(Path.Combine(_temp, "ayarlar.json"), "{ bozuk");
        Assert.Equal(AppSettings.DefaultPort, AppSettings.Load(_temp).Port);
        File.WriteAllText(Path.Combine(_temp, "ayarlar.json"), "{\"Port\": 80}");
        Assert.Equal(AppSettings.DefaultPort, AppSettings.Load(_temp).Port);
    }

    [Fact]
    public void Busy_port_is_skipped()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var busy = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.InRange(LocalNetwork.FreePort(busy), busy + 1, busy + 49);
        listener.Stop();
    }
}

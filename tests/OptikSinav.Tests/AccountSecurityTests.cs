using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.BLL;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;
using static OptikSinav.Tests.RoleSeparationTests;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>Testlerin rastgele şifreleri ve geçici şifreyle açılan hesaplar. Şifreler hiçbir dosyada yazmaz.</summary>
internal static class Secrets
{
    public static string New() => TemporaryPassword.New(new PasswordOwner("", null, null));

    /// <summary>Hesap açma veya şifre yenileme sonucunda bir kez gösterilen geçici şifre.</summary>
    public static async Task<string> TemporaryAsync(HttpResponseMessage response)
    {
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore); // tarayıcıda saklanmaz
        var password = Regex.Match(page, "<code class=\"user-select-all\">([^<]+)</code>").Groups[1].Value;
        Assert.Equal(TemporaryPassword.Length, password.Length);
        return password;
    }

    /// <summary>Geçici şifreyle giren kullanıcı kendi şifresini belirler.</summary>
    public static async Task<string> ChooseOwnAsync(HttpClient http, string temporary)
    {
        var own = New();
        var changed = await PostAsync(http, "/Account", "/Account/ChangePassword", new() { ["CurrentPassword"] = temporary, ["NewPassword"] = own, ["ConfirmPassword"] = own });
        Assert.Equal("/", changed.Headers.Location?.ToString());
        return own;
    }
}

/// <summary>Beklemeden "15 dakika sonra"yı sınamak için ileri alınabilen saat.</summary>
internal sealed class ShiftedClock : TimeProvider
{
    public TimeSpan Shift { get; set; }
    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Shift;
    public void Forward(double minutes) => Shift += TimeSpan.FromMinutes(minutes);
}

/// <summary>Şifre kuralları ve sistemin ürettiği geçici şifreler.</summary>
public class PasswordRulesTests
{
    private static readonly PasswordOwner Ahmet = new("Ahmet Yılmaz", "ayilmaz", 2005);

    [Theory]
    [InlineData("Kx7!mP", null)]
    [InlineData("Ab1!x", "en az 6 karakter")]
    [InlineData("Ahmet#9a", "adınız veya soyadınız")]
    [InlineData("yILMAZ#9a", "adınız veya soyadınız")] // büyük küçük ve ı/i farkı kuralı aşmaz
    [InlineData("AYilmaz#9k", "kullanıcı adınız")]
    [InlineData("Xy!2005k", "doğum yılınız")]
    [InlineData("Qw!123er", "ardışık")]
    [InlineData("Qw!4567er", "ardışık")]
    [InlineData("Qw!987er", "ardışık")]
    [InlineData("Qw!135er", null)]
    [InlineData("qw!135er", "büyük harf")]
    [InlineData("QW!135ER", "küçük harf")]
    [InlineData("Qw!abcer", "rakam içermelidir")]
    [InlineData("Qwx135er", "özel karakter")]
    [InlineData("Qwx 135er", "özel karakter")] // boşluk özel karakter sayılmaz
    public void Rules_of_the_requirements_form(string password, string? expected)
    {
        var problems = PasswordRules.Problems(password, Ahmet);
        if (expected is null) Assert.Empty(problems);
        else Assert.Contains(problems, p => p.Contains(expected));
    }

    [Theory]
    [InlineData("Işıl Çağ", "xISILx7!", false)]
    [InlineData("Işıl Çağ", "xcagX7!k", false)]
    [InlineData("Şükrü Öz", "SUKRU7!kd", false)]
    [InlineData("Dr. Er", "Drer!75Kx", true)] // iki harflik ad rastgele şifrede de geçebilir
    public void Turkish_letters_do_not_hide_the_name(string fullName, string password, bool allowed) =>
        Assert.Equal(allowed, PasswordRules.Problems(password, new PasswordOwner(fullName, null, null)).Count == 0);

    [Fact]
    public void Every_broken_rule_has_its_own_message()
    {
        var problems = PasswordRules.Problems("123", Ahmet);
        Assert.Equal(5, problems.Count); // kısa, büyük harf, küçük harf, özel karakter, ardışık
        Assert.Equal(problems.Count, problems.Distinct().Count());
        Assert.Empty(PasswordRules.Problems("Kx7!mP", new PasswordOwner("Ahmet Yılmaz", null, null))); // doğum yılı bilinmiyorsa diğerleri denetlenir
    }

    [Fact]
    public void Ten_thousand_temporary_passwords_all_pass_the_rules_and_never_repeat()
    {
        var made = Enumerable.Range(0, 10_000).Select(_ => TemporaryPassword.New(Ahmet)).ToList();
        Assert.All(made, p => Assert.Empty(PasswordRules.Problems(p, Ahmet)));
        Assert.All(made, p => Assert.Equal(12, p.Length));
        Assert.All(made, p => Assert.Equal(0, p.IndexOfAny(['l', 'I', '1', 'O', '0', '<', '&', '"', '\'', ' ']) + 1)); // elle yazılacak
        Assert.Equal(made.Count, made.Distinct().Count());
    }

    /// <summary>Şifreler PBKDF2-HMAC-SHA512, 100.000 yineleme ve 128 bit tuzla özetlenir (Identity v3 biçimi).</summary>
    [Fact]
    public void Password_hash_uses_the_promised_algorithm()
    {
        var (hasher, user, password) = (new PasswordHasher<ApplicationUser>(), new ApplicationUser(), Secrets.New());
        var hash = hasher.HashPassword(user, password);
        var bytes = Convert.FromBase64String(hash).AsSpan();
        Assert.Equal(1, bytes[0]);
        Assert.Equal((2u, 100_000u, 16u), (BinaryPrimitives.ReadUInt32BigEndian(bytes[1..]), BinaryPrimitives.ReadUInt32BigEndian(bytes[5..]), BinaryPrimitives.ReadUInt32BigEndian(bytes[9..])));
        Assert.NotEqual(hash, hasher.HashPassword(user, password)); // her seferinde başka tuz
    }
}

/// <summary>Son üç şifre ve geçici şifrenin zorunlu değiştirilmesi.</summary>
public class TemporaryPasswordTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly StudentTestHost _host = new(factory);

    [Fact]
    public async Task Last_three_passwords_cannot_be_chosen_again()
    {
        var (id, _, first) = await _host.AddUserAsync(AppRoles.OgretimElemani);
        string second = Secrets.New(), third = Secrets.New(), fourth = Secrets.New();
        async Task<IdentityResult> ChangeAsync(string from, string to)
        {
            using var scope = factory.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            return await users.ChangePasswordAsync((await users.FindByIdAsync(id))!, from, to);
        }

        Assert.True((await ChangeAsync(first, second)).Succeeded);
        Assert.True((await ChangeAsync(second, third)).Succeeded);
        foreach (var used in new[] { first, second, third })
            Assert.Contains("son 3 şifrenizden biri", Assert.Single((await ChangeAsync(third, used)).Errors).Description);
        Assert.True((await ChangeAsync(third, fourth)).Succeeded);
        Assert.False((await ChangeAsync(fourth, second)).Succeeded);
        Assert.True((await ChangeAsync(fourth, first)).Succeeded); // artık dördüncü eski şifre

        var history = await _host.DbAsync(db => db.PasswordHistory.Where(p => p.UserId == id).OrderBy(p => p.Id).ToListAsync());
        Assert.Equal(UsedPassword.Kept, history.Count);
        Assert.Equal(await _host.DbAsync(db => db.Users.Where(u => u.Id == id).Select(u => u.PasswordHash).SingleAsync()), history[^1].PasswordHash);
    }

    [Fact]
    public async Task New_account_opens_only_the_password_page_until_the_password_is_changed()
    {
        var admin = await _host.LoginAsync("yonetici");
        var course = await _host.AddCourseAsync("GECICI1");
        Assert.DoesNotContain("name=\"Password\"", await PageAsync(admin, "/Users/Create")); // şifreyi yönetici seçmez
        var name = "gecici-" + Guid.NewGuid().ToString("N")[..8];
        var temporary = await Secrets.TemporaryAsync(await PostUserAsync(admin, "/Users/Create", UserFields(name, AppRoles.OgretimElemani), course));
        Assert.False(await _host.DbAsync(db => db.AuditLogs.AnyAsync(l => l.Details!.Contains(temporary))));
        var id = await _host.DbAsync(db => db.Users.Where(u => u.UserName == name).Select(u => u.Id).SingleAsync());

        // Site: başka hiçbir sayfa açılmaz, form da gönderilemez
        var (http, login) = await _host.SignInAsync(name, temporary);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        foreach (var url in new[] { "/", "/Courses", $"/Courses/Details/{course}", "/Exams", "/Exams/Create", "/Reports", "/Templates" })
            Assert.Equal("/Account#sifre", (await http.GetAsync(url)).Headers.Location?.ToString());
        var page = await PageAsync(http, "/Account");
        Assert.Contains("Size verilen şifre geçicidir", page);
        Assert.DoesNotContain("Bilgilerim", page);
        Assert.DoesNotContain("href=\"/Exams\"", page);
        Assert.Equal("/Account#sifre", (await PostAsync(http, "/Account", "/Account", new() { ["FullName"] = "Başka Ad", ["UserName"] = name })).Headers.Location?.ToString());
        Assert.Equal("/Account#sifre", (await PostAsync(http, "/Account", "/Exams/Create", ExamFields(course))).Headers.Location?.ToString());

        // Telefon: yalnızca şifre değiştirme ve çıkış
        var store = new InMemoryTokenStore();
        var api = new OptikSinavApiClient(factory.CreateClient(), store);
        await api.LoginAsync(name, temporary);
        Assert.Equal(new AppMenu(false, false, false, false, false, Courses: false), (await api.GetMeAsync()).Menu);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<ApiException>(() => api.GetExamsAsync())).StatusCode);

        var phone = factory.CreateClient();
        phone.DefaultRequestHeaders.Authorization = new("Bearer", (await store.LoadAsync())!.AccessToken);
        Task<HttpResponseMessage> ChangeAsync(string current, string next) => phone.PostAsJsonAsync("api/auth/change-password", new ChangePasswordRequest(current, next));
        var refused = await phone.GetAsync("api/exams");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("geçici", (await refused.Content.ReadFromJsonAsync<OperationResponse>())!.Message);
        var own = Secrets.New();
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(Secrets.New(), own)).StatusCode);
        var weak = await ChangeAsync(temporary, "Qw!123er");
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Contains("ardışık", (await weak.Content.ReadFromJsonAsync<OperationResponse>())!.Message);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(temporary, temporary)).StatusCode);

        var changed = await ChangeAsync(temporary, own);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        phone.DefaultRequestHeaders.Authorization = new("Bearer", (await changed.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync("api/exams")).StatusCode);
        Assert.Contains("/Account/Login", (await http.GetAsync("/")).Headers.Location!.ToString()); // telefonda değişti: tarayıcı yeniden giriş ister
        Assert.False(await _host.DbAsync(db => db.Users.Where(u => u.Id == id).Select(u => u.HasFirstPassword).SingleAsync()));

        // Çıkışta telefondaki anahtar sunucuda da geçersiz olur
        Assert.Equal(HttpStatusCode.NoContent, (await phone.PostAsync("api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("api/exams")).StatusCode);
    }

    [Fact]
    public async Task Admin_gives_a_new_temporary_password_and_changes_apply_at_once()
    {
        var admin = await _host.LoginAsync("yonetici");
        var (http, id, name, secret) = await _host.SignInNewAsync(AppRoles.OgretimElemani);
        var edit = $"/Users/Edit/{id}";
        Assert.Contains("Yeni Geçici Şifre Ver", await PageAsync(admin, edit));

        var given = await Secrets.TemporaryAsync(await PostAsync(admin, edit, $"/Users/RenewPassword/{id}", []));
        Assert.Contains("/Account/Login", (await http.GetAsync("/")).Headers.Location!.ToString()); // açık oturum hemen kapanır
        Assert.Equal(HttpStatusCode.OK, (await _host.SignInAsync(name, secret)).Response.StatusCode); // eski şifre geçmez
        var (again, _) = await _host.SignInAsync(name, given);
        Assert.Equal("/Account#sifre", (await again.GetAsync("/")).Headers.Location?.ToString());
        await Secrets.ChooseOwnAsync(again, given);
        await PageAsync(again, "/");

        // Rol değişikliği ve pasifleştirme de beklemeden yansır
        Assert.Equal(HttpStatusCode.Redirect, (await PostUserAsync(admin, edit, UserFields(name, AppRoles.KontrolGorevlisi))).StatusCode);
        Assert.Contains("/Account/Login", (await again.GetAsync("/")).Headers.Location!.ToString());
        Assert.True(await _host.DbAsync(db => db.AuditLogs.AnyAsync(l => l.EntityId == id && l.Details!.Contains("Öğretim Elemanı → Kontrol Görevlisi"))));

        // Kendi şifresini buradan yenileyemez; kurumu dışındaki hesap için sayfa yoktur
        var self = await _host.DbAsync(db => db.Users.Where(u => u.UserName == "yonetici").Select(u => u.Id).SingleAsync());
        Assert.DoesNotContain("Yeni Geçici Şifre Ver", await PageAsync(admin, $"/Users/Edit/{self}"));
        Assert.Equal($"/Users/Edit/{self}", (await PostAsync(admin, edit, $"/Users/RenewPassword/{self}", [])).Headers.Location?.ToString());
        await PageAsync(admin, "/Users");
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, edit, "/Users/RenewPassword/yok", [])).StatusCode);
    }
}

/// <summary>15 dakika işlem yapılmayınca oturumun sunucuda kapanması; saat ileri alınarak sınanır.</summary>
public sealed class SessionTests : IAsyncDisposable
{
    private readonly ApiFactory _base = new();
    private readonly ShiftedClock _clock = new();
    private readonly WebApplicationFactory<Program> _app;

    public SessionTests() => _app = _base.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<TimeProvider>(_clock)));

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _base.DisposeAsync();
    }

    private async Task<HttpClient> SignInAsync(string user = "ogretmen")
    {
        var http = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var response = await PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = user, ["Password"] = _base.PasswordOf(user) });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return http;
    }

    private static async Task<int> LeftAsync(HttpResponseMessage response) => (await response.Content.ReadFromJsonAsync<Dictionary<string, int>>())!["left"];

    [Fact]
    public async Task Idle_session_is_closed_by_the_server_after_fifteen_minutes()
    {
        var http = await SignInAsync();
        _clock.Forward(14);
        await PageAsync(http, "/Exams");  // işlem: süre baştan başlar
        _clock.Forward(14);
        var page = await PageAsync(http, "/Exams");
        Assert.Contains("Oturumunuz 1 dakika içinde kapanacak", page);
        Assert.Contains("Oturumu Uzat", page);
        Assert.Matches("data-left=\"(900|899)\"", page);

        _clock.Forward(15.1);
        var closed = await http.GetAsync("/Exams?q=1");
        Assert.Equal(HttpStatusCode.Redirect, closed.StatusCode);
        var login = closed.Headers.Location!.PathAndQuery;
        Assert.StartsWith("/Account/Login?ReturnUrl=%2FExams%3Fq%3D1", login);
        Assert.EndsWith("&oturum=kapandi", login);
        Assert.Contains("15 dakika işlem yapılmadığı için", await PageAsync(http, login));
        Assert.Equal(HttpStatusCode.Redirect, (await http.GetAsync("/Exams")).StatusCode);

        using var scope = _app.Services.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().UserSessions.SingleAsync();
        Assert.Equal((SessionKind.Web, SessionEnd.IslemYapilmadi), (session.Kind, session.EndReason));
    }

    [Fact]
    public async Task Warning_asks_the_server_and_the_button_extends_the_session()
    {
        var http = await SignInAsync();
        var token = Regex.Match(await PageAsync(http, "/Account"), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        _clock.Forward(14);
        var left = await LeftAsync(await http.GetAsync("/Account/SessionStatus"));
        Assert.InRange(left, 1, 61);
        Assert.InRange(await LeftAsync(await http.GetAsync("/Account/SessionStatus")), 1, left); // sormak uzatmaz

        var extended = await http.PostAsync("/Account/ExtendSession", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.InRange(await LeftAsync(extended), 890, 900);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/Account/ExtendSession", null)).StatusCode); // başka site uzatamaz

        _clock.Forward(14.5);
        Assert.InRange(await LeftAsync(await http.GetAsync("/Account/SessionStatus")), 1, 31);
        _clock.Forward(1);
        Assert.Contains("/Account/Login", (await http.GetAsync("/Account/SessionStatus")).Headers.Location!.ToString());
    }


    [Fact]
    public async Task Phone_keys_stop_working_when_the_session_is_idle_even_after_a_restart()
    {
        var store = new InMemoryTokenStore();
        var api = new OptikSinavApiClient(_app.CreateClient(), store);
        await api.LoginAsync("ogretmen", _base.PasswordOf("ogretmen"));
        _clock.Forward(14);
        await api.GetExamsAsync();
        _clock.Forward(14);
        var tokens = (await store.LoadAsync())!;
        var refreshed = await _app.CreateClient().PostAsJsonAsync("api/auth/refresh", new RefreshRequest(tokens.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode); // yenilenen anahtar aynı oturumdadır

        // Uygulamanın içindeki site de aynı oturumu paylaşır: orada çalışmak telefonun süresini uzatır
        var web = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        using (var open = new HttpRequestMessage(HttpMethod.Post, "api/auth/web-session"))
        {
            open.Headers.Authorization = new("Bearer", tokens.AccessToken);
            Assert.Equal(HttpStatusCode.NoContent, (await web.SendAsync(open)).StatusCode);
        }
        _clock.Forward(10);
        await PageAsync(web, "/Exams");
        _clock.Forward(10);
        await api.GetExamsAsync();

        // Uygulama kapatılıp 15 dakika sonra açıldı: saklanan iki anahtar da geçmez
        _clock.Forward(15.1);
        var fresh = _app.CreateClient();
        fresh.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.GetAsync("api/exams")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.PostAsJsonAsync("api/auth/refresh", new RefreshRequest(tokens.RefreshToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.PostAsync("api/auth/web-session", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await web.GetAsync("/Exams")).StatusCode);
        var expired = await Assert.ThrowsAsync<ApiException>(() => new OptikSinavApiClient(_app.CreateClient(), store).GetExamsAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
    }

    [Fact]
    public async Task Copied_cookie_does_not_work_after_logout()
    {
        var http = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var page = await http.GetAsync("/Account/Login");
        string Cookies(HttpResponseMessage response) => string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));
        string Token(string html) => Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string cookies, Dictionary<string, string>? form = null)
        {
            var request = new HttpRequestMessage(method, url) { Content = form is null ? null : new FormUrlEncodedContent(form) };
            request.Headers.Add("Cookie", cookies);
            return await http.SendAsync(request);
        }

        var guest = Cookies(page);
        var login = await SendAsync(HttpMethod.Post, "/Account/Login", guest, new()
        {
            ["__RequestVerificationToken"] = Token(await page.Content.ReadAsStringAsync()), ["UserNameOrEmail"] = "ogretmen", ["Password"] = _base.PasswordOf("ogretmen")
        });
        var signedIn = guest + "; " + Cookies(login);
        var home = await SendAsync(HttpMethod.Get, "/Exams", signedIn);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.DoesNotContain(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith("OptikSinav.Auth") && c.Contains("expires", StringComparison.OrdinalIgnoreCase)); // tarayıcı kapanınca silinir

        await SendAsync(HttpMethod.Post, "/Account/Logout", signedIn, new() { ["__RequestVerificationToken"] = Token(await home.Content.ReadAsStringAsync()) });
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(HttpMethod.Get, "/Exams", signedIn)).StatusCode);
    }
}

/// <summary>E-postayla şifre yenileme: bağlantı, süre, tek kullanım, istek sınırları ve gönderim ayarları.</summary>
public sealed class PasswordResetTests : IAsyncDisposable
{
    private readonly DesktopFactory _base = new();
    private readonly ShiftedClock _clock = new();
    private readonly string _outbox;
    private readonly WebApplicationFactory<Program> _app;
    private string _password = Secrets.New();

    public PasswordResetTests()
    {
        _outbox = Path.Combine(_base.Folder, "giden");
        _app = Start(_outbox);
    }

    private WebApplicationFactory<Program> Start(string? pickup) => _base.WithWebHostBuilder(b =>
    {
        if (pickup is not null) b.UseSetting("Mail:PickupFolder", pickup).UseSetting("Mail:ResponseSeconds", "0"); // dosyaya yazmak anında biter
        b.ConfigureServices(s => s.AddSingleton<TimeProvider>(_clock));
    });

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _base.DisposeAsync();
    }

    private static HttpClient Browser(WebApplicationFactory<Program> app) => app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private async Task<string> AddUserAsync(string name, string role = AppRoles.OgretimElemani)
    {
        using var scope = _app.Services.CreateScope();
        var (users, db) = (scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        var institution = await db.Institutions.FirstOrDefaultAsync() ?? new Institution { Name = "Deneme Üniversitesi" };
        var user = new ApplicationUser { UserName = name, Email = name + "@example.test", FullName = "Yenileme Deneme", Institution = institution };
        Assert.True((await users.CreateAsync(user, _password)).Succeeded);
        await users.AddToRoleAsync(user, role);
        return user.Id;
    }

    private async Task<T> DbAsync<T>(Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = _app.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    /// <summary>İstekler başka başka adreslerden gelir; adres sınırı yalnızca sınandığı yerde devreye girsin.</summary>
    private int _visitor;
    private async Task<(HttpStatusCode Status, string Html)> AskAsync(string account, string? address = null, WebApplicationFactory<Program>? app = null)
    {
        _base.Caller = IPAddress.Parse(address ?? $"192.0.2.{++_visitor}");
        var response = await PostAsync(Browser(app ?? _app), "/Account/ForgotPassword", "/Account/ForgotPassword", new() { ["Account"] = account });
        _base.Caller = IPAddress.Loopback;
        return (response.StatusCode, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    private string[] Mails() => Directory.Exists(_outbox) ? [.. Directory.GetFiles(_outbox).Order()] : [];
    private string LastLink() => new Uri(Regex.Match(File.ReadAllText(Mails()[^1]), "http://localhost\\S+").Value).PathAndQuery;

    private async Task<(HttpStatusCode Status, string Html)> SetAsync(string link, string password)
    {
        var http = Browser(_app);
        var token = Regex.Match(link, "token=(.+)$").Groups[1].Value;
        var response = await PostAsync(http, link, "/Account/ResetPassword", new() { ["Token"] = token, ["NewPassword"] = password, ["ConfirmPassword"] = password });
        return (response.StatusCode, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    private async Task<(HttpClient Http, HttpStatusCode Status)> LoginAsync(string user, string password)
    {
        var http = Browser(_app);
        return (http, (await PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = user, ["Password"] = password })).StatusCode);
    }

    [Fact]
    public async Task Link_in_the_email_sets_a_new_password_once()
    {
        var id = await AddUserAsync("unutkan");
        var (open, _) = await LoginAsync("unutkan", _password);
        await PageAsync(open, "/Account");

        var asked = await AskAsync("unutkan@example.test", "127.0.0.1");
        Assert.Contains("Bu bilgilerle bir hesap varsa", asked.Html);
        Assert.Contains(_outbox, asked.Html); // deneme paketi: klasör yalnızca bu bilgisayarda gösterilir
        var mail = File.ReadAllText(Assert.Single(Mails()));
        Assert.Contains("Kime: unutkan@example.test", mail);
        var link = LastLink();

        // Veritabanında bağlantının kendisi yoktur, özeti vardır
        var token = Regex.Match(link, "token=(.+)$").Groups[1].Value;
        Assert.Equal(43, token.Length); // 32 bayt
        var request = await DbAsync(db => db.PasswordResetRequests.SingleAsync());
        Assert.Equal((id, 64, TimeSpan.FromMinutes(30)), (request.UserId, request.TokenHash!.Length, request.ExpiresAt - request.CreatedAt));
        Assert.DoesNotContain(token, request.TokenHash);

        var opened = await Browser(_app).GetAsync(link);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.True(opened.Headers.CacheControl!.NoStore);
        Assert.Equal("no-referrer", Assert.Single(opened.Headers.GetValues("Referrer-Policy")));

        // Kurala uymayan şifre bağlantıyı harcamaz; önceki şifre de kabul edilmez
        Assert.Contains("ardışık", (await SetAsync(link, "Qw!123er")).Html);
        Assert.Contains("son 3 şifrenizden biri", (await SetAsync(link, _password)).Html);
        await DbAsync(db => db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, DateTimeOffset.UtcNow.AddMinutes(10)).SetProperty(u => u.HasFirstPassword, true)));

        var next = Secrets.New();
        Assert.Equal(HttpStatusCode.Redirect, (await SetAsync(link, next)).Status);
        Assert.Contains("artık geçerli değil", await PageAsync(Browser(_app), link)); // ikinci kez kullanılamaz
        Assert.Contains("/Account/Login", (await open.GetAsync("/Account")).Headers.Location!.ToString()); // açık oturum kapandı
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync("unutkan", _password)).Status);
        var (fresh, status) = await LoginAsync("unutkan", next); // kilit kalktı
        Assert.Equal(HttpStatusCode.Redirect, status);
        await PageAsync(fresh, "/"); // kendi belirlediği şifre geçici sayılmaz
    }

    [Fact]
    public async Task Links_expire_and_only_the_last_one_works()
    {
        await AddUserAsync("bekleyen");
        await AskAsync("bekleyen");
        var first = LastLink();
        _clock.Forward(2);
        await AskAsync("bekleyen");
        var second = LastLink();
        Assert.NotEqual(first, second);
        Assert.Contains("artık geçerli değil", await PageAsync(Browser(_app), first));
        Assert.DoesNotContain("artık geçerli değil", await PageAsync(Browser(_app), second));
        _clock.Forward(30.1);
        Assert.Contains("artık geçerli değil", await PageAsync(Browser(_app), second));
        Assert.Contains("artık geçerli değil", await PageAsync(Browser(_app), "/Account/ResetPassword"));

        // Pasif hesaba bağlantı gitmez
        await DbAsync(db => db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        var before = Mails().Length;
        Assert.Contains("Bu bilgilerle bir hesap varsa", (await AskAsync("bekleyen")).Html);
        Assert.Equal(before, Mails().Length);
    }

    [Fact]
    public async Task Request_limits_hold_and_never_tell_whether_the_account_exists()
    {
        await AddUserAsync("sinirli");
        static string Text(string html) => Regex.Replace(Regex.Match(html, "(?s)<div class=\"card-glass\">.*</main>").Value, "value=\"[^\"]*\"", "");

        // Olmayan hesap: yanıt aynı, e-posta yok
        var known = await AskAsync("sinirli");
        var unknown = await AskAsync("boyle-biri-yok");
        Assert.Equal(Text(known.Html), Text(unknown.Html));
        Assert.Equal(known.Status, unknown.Status);
        Assert.Single(Mails());

        // Hesap sınırı (60 sn'de 1, 15 dk'da 3, 24 saatte 10): yanıt yine aynı, e-posta gitmez
        Assert.Equal(Text(known.Html), Text((await AskAsync("sinirli")).Html));
        Assert.Single(Mails());
        foreach (var expected in new[] { 2, 3, 3 })
        {
            _clock.Forward(1.1);
            await AskAsync("sinirli");
            Assert.Equal(expected, Mails().Length);
        }
        for (var i = 0; i < 10; i++)
        {
            _clock.Forward(16);
            await AskAsync("sinirli");
        }
        Assert.Equal(10, Mails().Length);
        _clock.Forward(24 * 60);
        await AskAsync("sinirli");
        Assert.Equal(11, Mails().Length);
    }

    [Fact]
    public async Task One_address_cannot_send_many_requests()
    {
        const string address = "198.51.100.9";
        Assert.Equal(HttpStatusCode.OK, (await AskAsync("a", address)).Status);
        var second = await AskAsync("b", address);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.Status);
        Assert.Contains("çok fazla istek", second.Html);
        Assert.Equal(HttpStatusCode.OK, (await AskAsync("b", "198.51.100.10")).Status);
        foreach (var expected in new[] { HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests })
        {
            _clock.Forward(1.1);
            Assert.Equal(expected, (await AskAsync("c", address)).Status);
        }
        _clock.Forward(31 * 24 * 60);
        await AskAsync("d", address);
        Assert.Equal(1, await DbAsync(db => db.PasswordResetRequests.CountAsync())); // 30 günden eski kayıtlar silinir
    }

    [Fact]
    public async Task Mail_settings_are_entered_on_the_own_computer_and_the_link_is_sent()
    {
        await using var app = Start(pickup: null); // gerçek gönderim, bilgisayarın içindeki küçük bir posta sunucusuna
        await AddUserAsync("patron", AppRoles.Yonetici);
        await AddUserAsync("alici");
        Assert.Contains("e-posta gönderimi ayarlanmamış", await PageAsync(Browser(app), "/Account/ForgotPassword"));

        var admin = Browser(app);
        await PostAsync(admin, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = "patron", ["Password"] = _password });
        using var server = new SmtpStub();
        var secret = Guid.NewGuid().ToString("N");
        Dictionary<string, string> Fields(string site, string password) => new()
        {
            ["Host"] = "127.0.0.1", ["Port"] = server.Port.ToString(), ["Account"] = "gonderen@example.test", ["Password"] = password, ["SiteAddress"] = site
        };
        async Task<string> RefusedAsync(string site, string password) =>
            WebUtility.HtmlDecode(await (await PostAsync(admin, "/MailSettings", "/MailSettings", Fields(site, password))).Content.ReadAsStringAsync());
        Assert.Contains("https:// ile başlayan", await RefusedAsync("http://optik.example.test", secret)); // anahtar şifresiz gitmesin
        Assert.Contains("uygulama şifresini yazın", await RefusedAsync("https://optik.example.test", ""));
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, "/MailSettings", "/MailSettings", Fields("https://optik.example.test/", secret))).StatusCode);

        // Şifre ne sayfada, ne kayıtlarda, ne de veritabanında açık durur; boş bırakılırsa kalır
        Assert.DoesNotContain(secret, await PageAsync(admin, "/MailSettings"));
        Assert.False(await DbAsync(db => db.MailSettings.AnyAsync(m => m.ProtectedPassword.Contains(secret))));
        Assert.False(await DbAsync(db => db.AuditLogs.AnyAsync(l => l.Details!.Contains(secret))));
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, "/MailSettings", "/MailSettings", Fields("https://optik.example.test", ""))).StatusCode);

        await PostAsync(admin, "/MailSettings", "/MailSettings/Test", []);
        Assert.Contains("patron@example.test adresine gönderildi", await PageAsync(admin, "/MailSettings"));
        Assert.Contains("Bu bilgilerle bir hesap varsa", (await AskAsync("alici", app: app)).Html);
        Assert.Contains("RCPT TO:<alici@example.test>", server.Commands);
        Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), server.Commands); // sunucuya kayıtlı şifreyle girildi
        Assert.Contains("https://optik.example.test/Account/ResetPassword?token=", server.LastBody);

        // Sunucu çalışmıyorsa hesabı olana da olmayana da aynı yanıt
        server.Dispose();
        _clock.Forward(2);
        foreach (var account in new[] { "alici", "boyle-biri-yok" })
            Assert.Contains("Mail şu an iletilemedi, lütfen daha sonra tekrar deneyin.", (await AskAsync(account, app: app)).Html);

        // Ağdan veya internetten yönetici de olsa sayfa yoktur
        _base.Caller = IPAddress.Parse("192.168.1.50");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/MailSettings")).StatusCode);
        Assert.DoesNotContain("/MailSettings", await PageAsync(admin, "/Users"));
        _base.Caller = IPAddress.Loopback;
        Assert.Contains("/MailSettings", await PageAsync(admin, "/Users"));
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, "/MailSettings", "/MailSettings/Remove", [])).StatusCode);
        Assert.Contains("e-posta gönderimi ayarlanmamış", await PageAsync(Browser(app), "/Account/ForgotPassword"));
    }

    [Fact]
    public async Task Only_the_admin_opens_the_mail_settings()
    {
        await AddUserAsync("hoca");
        var (http, _) = await LoginAsync("hoca", _password);
        Assert.Contains("AccessDenied", (await http.GetAsync("/MailSettings")).Headers.Location!.ToString());
        Assert.Contains("/Account/Login", (await Browser(_app).GetAsync("/MailSettings")).Headers.Location!.ToString());
    }

    /// <summary>Gelen e-postayı saklayan en küçük SMTP sunucusu; yalnızca bu bilgisayarın içinden erişilir.</summary>
    private sealed class SmtpStub : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public List<string> Commands { get; } = [];
        public string LastBody { get; private set; } = "";
        public int Port { get; }

        public SmtpStub()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                try { while (true) await ServeAsync(await _listener.AcceptTcpClientAsync()); }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException) { } // test bitti
            });
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            using var writer = new StreamWriter(client.GetStream(), Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
            await writer.WriteLineAsync("220 deneme");
            while (await reader.ReadLineAsync() is { } line)
            {
                lock (Commands) Commands.Add(line);
                if (line.StartsWith("EHLO")) await writer.WriteLineAsync("250-deneme\r\n250 AUTH LOGIN");
                else if (line.StartsWith("AUTH LOGIN", StringComparison.OrdinalIgnoreCase)) await writer.WriteLineAsync(line.Length > 11 ? "334 UGFzc3dvcmQ6" : "334 VXNlcm5hbWU6");
                else if (line == "DATA")
                {
                    await writer.WriteLineAsync("354 yaz");
                    var body = new StringBuilder();
                    while (await reader.ReadLineAsync() is { } part and not ".") body.Append(part).Append('\n');
                    var encoded = body.ToString().Split("\n\n", 2)[1].Replace("\n", "");
                    LastBody = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                    await writer.WriteLineAsync("250 alindi");
                }
                else if (line == "QUIT") { await writer.WriteLineAsync("221 hosca kal"); return; }
                else if (line.Length > 0 && !line.Contains(' ')) await writer.WriteLineAsync("235 giris tamam"); // AUTH LOGIN'in şifresi
                else await writer.WriteLineAsync("250 tamam");
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}

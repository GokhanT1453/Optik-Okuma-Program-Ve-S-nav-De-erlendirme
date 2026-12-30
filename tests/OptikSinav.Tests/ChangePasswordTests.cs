using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;
using static OptikSinav.Tests.WebPanelTests;

namespace OptikSinav.Tests;

/// <summary>Hesabım sayfası: kullanıcının kendi bilgilerini ve şifresini değiştirmesi. Şifreler her çalıştırmada rastgele üretilir.</summary>
public class ChangePasswordTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Url = "/Account", PasswordUrl = "/Account/ChangePassword";
    private static string NewSecret() => Secrets.New();

    private async Task<(string User, string Password)> CreateUserAsync()
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var (name, password) = ("sifre-" + Guid.NewGuid().ToString("N")[..8], NewSecret());
        var user = new ApplicationUser { UserName = name, Email = name + "@example.test", FullName = "Şifre Deneme", IsActive = true };
        Assert.True((await users.CreateAsync(user, password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, AppRoles.OgretimElemani)).Succeeded);
        return (name, password);
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient http, string user, string password) =>
        (await PostAsync(http, "/Account/Login", "/Account/Login", new() { ["UserNameOrEmail"] = user, ["Password"] = password })).StatusCode;

    private static async Task<(HttpStatusCode Status, string Html)> ChangeAsync(HttpClient http, string current, string next, string? repeat = null)
    {
        var response = await PostAsync(http, Url, PasswordUrl, new() { ["CurrentPassword"] = current, ["NewPassword"] = next, ["ConfirmPassword"] = repeat ?? next });
        return (response.StatusCode, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    private static async Task<(HttpStatusCode Status, string Html)> SaveAsync(HttpClient http, string fullName, string userName, string email, string password = "")
    {
        var response = await PostAsync(http, Url, Url, new()
        {
            ["FullName"] = fullName, ["UserName"] = userName, ["Email"] = email, ["AccountPassword"] = password,
            ["Role"] = AppRoles.Yonetici, ["IsActive"] = "true", ["Id"] = "baskasi" // sayfada olmayan alanlar dikkate alınmaz
        });
        return (response.StatusCode, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    private HttpClient NewBrowser() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private async Task<(ApplicationUser User, IList<string> Roles)> FindAsync(string id)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(id))!;
        return (user, await users.GetRolesAsync(user));
    }

    private async Task<string> IdOfAsync(string userName)
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync(userName))!.Id;
    }

    [Fact]
    public async Task User_edits_own_details_on_the_account_page()
    {
        var (name, password) = await CreateUserAsync();
        var (id, email) = (await IdOfAsync(name), name + "@example.test");
        HttpClient here = NewBrowser(), other = NewBrowser();
        await LoginAsync(here, name, password);
        await LoginAsync(other, name, password);

        var page = await PageAsync(here, Url);
        Assert.Contains("Bilgilerim", page);
        Assert.Contains("Öğretim Elemanı", page);
        Assert.Contains($"value=\"{email}\"", page);

        // Yalnızca ad: şifre sorulmaz, menüdeki ad hemen yenilenir
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(here, " Dr. Işıl Çağ ", name, email)).Status);
        var home = await PageAsync(here, "/");
        Assert.Contains("<span class=\"rail-name\">Dr. Işıl Çağ</span>", home);
        Assert.Contains("aria-hidden=\"true\">IÇ</span>", home);

        // Giriş bilgileri: şifresiz veya yanlış şifreyle değişmez
        var next = name + "-yeni";
        Assert.Contains("şimdiki şifrenizi yazın", (await SaveAsync(here, "Dr. Işıl Çağ", next, email)).Html);
        Assert.Contains("bu değil", (await SaveAsync(here, "Dr. Işıl Çağ", next, email, NewSecret())).Html);
        Assert.Contains("şimdiki şifrenizi yazın", (await SaveAsync(here, "Dr. Işıl Çağ", name, next + "@example.test")).Html);
        Assert.Equal((name, email), ((await FindAsync(id)).User.UserName, (await FindAsync(id)).User.Email));

        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(here, "Dr. Işıl Çağ", next, next + "@example.test", password)).Status);
        Assert.Contains(next, await PageAsync(here, Url));
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/")).StatusCode); // şifre değişmedi: diğer cihaz açık kalır

        var (user, roles) = await FindAsync(id);
        Assert.Equal((next, next + "@example.test", "Dr. Işıl Çağ"), (user.UserName, user.Email, user.FullName));
        Assert.Equal([AppRoles.OgretimElemani], roles); // gönderilen rol dikkate alınmadı

        Assert.Equal(HttpStatusCode.OK, await LoginAsync(NewBrowser(), name, password));
        Assert.Equal(HttpStatusCode.Redirect, await LoginAsync(NewBrowser(), next, password));
        Assert.Equal(HttpStatusCode.Redirect, await LoginAsync(NewBrowser(), next + "@example.test", password));

        using var scope = factory.Services.CreateScope();
        var logs = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogs.Where(l => l.Action == "HesapGuncellendi" && l.EntityId == id).ToList();
        Assert.Equal(2, logs.Count);
        Assert.Contains(logs, l => l.Details!.Contains($"{name} → {next}"));
        Assert.DoesNotContain(logs, l => l.Details!.Contains(password));
    }

    [Fact]
    public async Task Details_of_another_user_or_invalid_values_are_refused()
    {
        var (name, password) = await CreateUserAsync();
        var (taken, _) = await CreateUserAsync();
        var (id, email) = (await IdOfAsync(name), name + "@example.test");
        var http = NewBrowser();
        await LoginAsync(http, name, password);

        var sameName = await SaveAsync(http, "Başka Ad", taken, email, password);
        Assert.Contains("Bu kullanıcı adı zaten kullanılıyor", sameName.Html);
        Assert.Contains("Şifre Deneme</div>", sameName.Html); // sayfanın başında kaydedilmemiş ad görünmez
        Assert.DoesNotContain(password, sameName.Html);
        Assert.Contains("Bu e-posta adresi zaten kullanılıyor", (await SaveAsync(http, "Başka Ad", name, taken + "@example.test", password)).Html);
        Assert.Contains("Ad soyad zorunludur", (await SaveAsync(http, "  ", name, email)).Html);
        Assert.Contains("Yalnızca harf", (await SaveAsync(http, "Başka Ad", "çok güzel", email, password)).Html);
        Assert.Contains("Geçerli bir e-posta", (await SaveAsync(http, "Başka Ad", name, "adres", password)).Html);
        Assert.Equal(("Şifre Deneme", name, email), ((await FindAsync(id)).User.FullName, (await FindAsync(id)).User.UserName, (await FindAsync(id)).User.Email));

        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(http, "Şifre Deneme", name, email)).Status); // değişiklik yok
        Assert.Contains("Değiştirilen bir bilgi yok", await PageAsync(http, Url));
    }

    [Fact]
    public async Task Phone_app_reaches_the_account_page_and_sees_the_new_name()
    {
        var (name, password) = await CreateUserAsync();
        var http = NewBrowser();
        await LoginAsync(http, name, password);

        // 1.4 sürümlü uygulamanın "Şifremi değiştir" satırı eski adresi açar
        var old = await http.GetAsync(PasswordUrl);
        Assert.Equal(HttpStatusCode.Redirect, old.StatusCode);
        Assert.Equal("/Account#sifre", old.Headers.Location!.ToString());

        // Bilgi değişince uygulamanın adı aldığı yer de yenilenir
        var api = factory.NewClient();
        await api.LoginAsync(name, password);
        await SaveAsync(http, "Yeni Ad", name, name + "@example.test");
        Assert.Equal("Yeni Ad", (await api.GetMeAsync()).FullName);
    }

    [Fact]
    public async Task User_changes_own_password_and_other_devices_are_signed_out()
    {
        await using var app = factory.WithWebHostBuilder(_ => { }); // giriş deneme sınırı diğer testlerle paylaşılmasın
        HttpClient Browser() => app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var (user, old) = await CreateUserAsync();
        var next = NewSecret();

        HttpClient here = Browser(), other = Browser();
        Assert.Equal(HttpStatusCode.Redirect, await LoginAsync(here, user, old));
        Assert.Equal(HttpStatusCode.Redirect, await LoginAsync(other, user, old));
        var phone = new InMemoryTokenStore();
        var api = new OptikSinavApiClient(app.CreateClient(), phone);
        await api.LoginAsync(user, old);
        var token = (await phone.LoadAsync())!;

        Assert.Contains($"href=\"{Url}\"", await PageAsync(here, "/")); // menüden ulaşılır

        // Hatalı denemeler: hiçbiri şifreyi değiştirmez
        Assert.Contains("Şimdiki şifreniz bu değil", (await ChangeAsync(here, NewSecret(), next)).Html);
        Assert.Contains("aynısı değil", (await ChangeAsync(here, old, next, NewSecret())).Html);
        Assert.Contains("aynı olamaz", (await ChangeAsync(here, old, old)).Html);
        Assert.Contains("kaynak kodunda", (await ChangeAsync(here, old, factory.PasswordOf("ogretmen"))).Html);
        Assert.Contains("en az 6", (await ChangeAsync(here, old, "Aa1")).Html);
        var weak = await ChangeAsync(here, old, "sadecekucukharf");
        Assert.Equal(HttpStatusCode.OK, weak.Status);
        Assert.DoesNotContain(old, weak.Html); // yazılan şifre sayfaya geri gelmez
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/")).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await ChangeAsync(here, old, next)).Status);

        Assert.Equal(HttpStatusCode.OK, (await here.GetAsync("/")).StatusCode);        // bu cihazda oturum açık kalır
        Assert.Equal(HttpStatusCode.Redirect, (await other.GetAsync("/")).StatusCode); // diğer tarayıcı girişe döner
        var refresh = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(app.CreateClient(), "api/auth/refresh", new RefreshRequest(token.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);                 // telefon da yeniden giriş ister

        Assert.Equal(HttpStatusCode.OK, await LoginAsync(Browser(), user, old));       // eski şifre geçmez
        Assert.Equal(HttpStatusCode.Redirect, await LoginAsync(Browser(), user, next));
    }

    [Fact]
    public async Task Repeated_wrong_current_password_locks_the_account()
    {
        var (user, password) = await CreateUserAsync();
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(http, user, password);
        for (var i = 0; i < 4; i++) Assert.Contains("bu değil", (await ChangeAsync(http, NewSecret(), NewSecret())).Html);
        Assert.Contains("15 dakika", (await ChangeAsync(http, NewSecret(), NewSecret())).Html);
        Assert.Contains("15 dakika", (await ChangeAsync(http, password, NewSecret())).Html); // doğru şifre de kilit süresince kabul edilmez
    }

    [Theory]
    [InlineData(Url)]
    [InlineData(PasswordUrl)]
    public async Task Page_requires_sign_in(string url)
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await http.GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString());
    }
}
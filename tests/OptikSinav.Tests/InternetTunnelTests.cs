using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.Tests;

/// <summary>
/// Masaüstü uygulaması internete tünelle (Tailscale Funnel) açıldığında: tünel isteği bu bilgisayardan http ile iletir,
/// ziyaretçinin adresini ve https kullandığını başlıklarla bildirir.
/// </summary>
public class InternetTunnelTests
{
    private const string PublicName = "optik.ornek.ts.net";

    private readonly string _password = Secrets.New();

    private static HttpClient Client(DesktopFactory factory, string? visitor = null, string? scheme = null, bool redirect = false)
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(scheme is null ? "http://localhost" : $"http://{PublicName}"), AllowAutoRedirect = redirect, HandleCookies = false
        });
        if (visitor is not null) http.DefaultRequestHeaders.Add("X-Forwarded-For", visitor);
        if (scheme is not null) http.DefaultRequestHeaders.Add("X-Forwarded-Proto", scheme);
        return http;
    }

    /// <summary>İlk yönetici, kurallara uygun olarak bilgisayarın kendisinden açılır ve kurumunu seçer.</summary>
    private async Task CreateAdministratorAsync(DesktopFactory factory)
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var html = await http.GetStringAsync("/Setup");
        var created = await http.PostAsync("/Setup", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value,
            ["FullName"] = "Deneme Yöneticisi", ["UserName"] = "deneme", ["Email"] = "deneme@example.com",
            ["Password"] = _password, ["ConfirmPassword"] = _password
        }));
        Assert.Equal("/", created.Headers.Location?.ToString());
        Assert.Equal("/", (await WebPanelTests.PostAsync(http, "/Institution", "/Institution/Choose", new() { ["name"] = "Ege Üniversitesi" })).Headers.Location?.ToString());
    }

    [Fact]
    public async Task First_administrator_cannot_be_created_from_the_internet()
    {
        await using var factory = new DesktopFactory();
        Assert.Equal(HttpStatusCode.OK, (await Client(factory).GetAsync("/Setup")).StatusCode); // bilgisayarın kendisi

        Assert.Equal(HttpStatusCode.NotFound, (await Client(factory, "203.0.113.7", "https").GetAsync("/Setup")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(factory, "127.0.0.1", "https").GetAsync("/Setup")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(factory, null, "https").GetAsync("/Setup")).StatusCode); // tünel adresi bildirmese de

        // Ağdaki bir cihaz başlık ekleyerek bu bilgisayar gibi görünemez
        factory.Caller = IPAddress.Parse("192.168.1.50");
        Assert.Equal(HttpStatusCode.NotFound, (await Client(factory, "127.0.0.1").GetAsync("/Setup")).StatusCode);
    }

    [Fact]
    public async Task Addresses_and_cookies_are_https_only_through_the_tunnel()
    {
        await using var factory = new DesktopFactory();
        await CreateAdministratorAsync(factory);

        var tunnel = Client(factory, "203.0.113.7", "https");
        Assert.StartsWith($"https://{PublicName}/Account/Login", (await tunnel.GetAsync("/Courses")).Headers.Location?.ToString());
        var cookies = (await tunnel.GetAsync("/Account/Login")).Headers.GetValues("Set-Cookie").ToList();
        Assert.NotEmpty(cookies);
        Assert.All(cookies, c => Assert.Contains("; secure", c, StringComparison.OrdinalIgnoreCase));

        // Yerel ağdaki http kullanımı değişmedi
        factory.Caller = IPAddress.Parse("192.168.1.50");
        var local = Client(factory);
        Assert.StartsWith("http://localhost/Account/Login", (await local.GetAsync("/Courses")).Headers.Location?.ToString());
        Assert.All((await local.GetAsync("/Account/Login")).Headers.GetValues("Set-Cookie"), c => Assert.DoesNotContain("; secure", c, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Phone_app_works_through_the_tunnel_and_the_real_address_is_logged()
    {
        await using var factory = new DesktopFactory();
        await CreateAdministratorAsync(factory);

        var api = new OptikSinavApiClient(Client(factory, "203.0.113.7", "https"), new InMemoryTokenStore());
        await api.LoginAsync("deneme", _password);
        Assert.True((await api.GetMeAsync()).Menu!.Users);

        // Uygulamanın içindeki site sayfaları
        var session = await api.OpenWebSessionAsync();
        Assert.All(session, c => Assert.Contains("; secure", c, StringComparison.OrdinalIgnoreCase));
        var pages = Client(factory, "203.0.113.7", "https");
        pages.DefaultRequestHeaders.Add("Cookie", string.Join("; ", session.Select(c => c.Split(';')[0])));
        Assert.Equal(HttpStatusCode.OK, (await pages.GetAsync("/Users")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var log = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogs.SingleAsync(a => a.Action == "MobilGirisYapildi");
        Assert.Equal("203.0.113.7", log.IpAddress);
    }

    [Fact]
    public async Task Development_server_with_demo_accounts_is_closed_to_the_internet()
    {
        await using var factory = new ApiFactory(); // demo hesaplı geliştirme ortamı
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().GetAsync("/Account/Login")).StatusCode);

        var tunnel = factory.CreateClient();
        tunnel.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        Assert.Equal(HttpStatusCode.Forbidden, (await tunnel.GetAsync("/Account/Login")).StatusCode);
        var login = await tunnel.PostAsJsonAsync("api/auth/login", new LoginRequest("ogretmen", factory.PasswordOf("ogretmen")));
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
    }

    [Fact]
    public async Task Demo_passwords_are_refused_from_the_internet_but_still_work_locally()
    {
        await using var development = new ApiFactory(); // demo hesapların tanımlı olduğu ayarlar
        var demo = development.Services.GetRequiredService<IConfiguration>().GetSection("SeedUsers").GetChildren().Select(s => s["Password"]!).Distinct().ToList();
        Assert.NotEmpty(demo);

        // Terminaldeki sistemden masaüstüne aktarılmış veri: demo hesaplar da gelmiş
        await using var factory = new DesktopFactory();
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            for (var i = 0; i < demo.Count; i++)
            {
                var user = new ApplicationUser { UserName = "eski" + i, Email = $"eski{i}@example.com", FullName = "Eski Hesap" };
                Assert.True((await users.CreateAsync(user, demo[i])).Succeeded);
                await users.AddToRoleAsync(user, AppRoles.Yonetici);
            }
        }

        for (var i = 0; i < demo.Count; i++)
        {
            var login = new LoginRequest("eski" + i, demo[i]);
            Assert.Equal(HttpStatusCode.OK, (await Client(factory).PostAsJsonAsync("api/auth/login", login)).StatusCode);
            var refused = await Client(factory, "203.0.113.7", "https").PostAsJsonAsync("api/auth/login", login);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("demo", await refused.Content.ReadAsStringAsync());
        }

        // Sitenin giriş sayfası da aynı kuralı uygular
        async Task<HttpResponseMessage> SignInAsync(HttpClient http)
        {
            var page = await http.GetAsync("/Account/Login");
            http.DefaultRequestHeaders.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
            return await http.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Regex.Match(await page.Content.ReadAsStringAsync(), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value,
                ["UserNameOrEmail"] = "eski0", ["Password"] = demo[0]
            }));
        }
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(Client(factory))).StatusCode);
        var web = await SignInAsync(Client(factory, "203.0.113.8", "https"));
        Assert.Equal(HttpStatusCode.OK, web.StatusCode);
        Assert.Contains("demo şifresini kullandığı için", WebUtility.HtmlDecode(await web.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task One_visitor_trying_passwords_does_not_block_the_others()
    {
        await using var factory = new DesktopFactory();
        await CreateAdministratorAsync(factory);
        async Task<HttpStatusCode> TryAsync(string visitor, string user, string password) =>
            (await Client(factory, visitor, "https").PostAsJsonAsync("api/auth/login", new LoginRequest(user, password))).StatusCode;

        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync("203.0.113.7", "yok" + i, "yanlis"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await TryAsync("203.0.113.7", "deneme", _password));
        Assert.Equal(HttpStatusCode.OK, await TryAsync("198.51.100.20", "deneme", _password));
    }
}

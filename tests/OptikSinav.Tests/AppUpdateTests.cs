using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using OptikSinav.Client;
using OptikSinav.UI.Hosting;

namespace OptikSinav.Tests;

/// <summary>Android uygulamasının kendini güncellemesi: sunucunun verdiği sürüm bilgisi, dosyanın inmesi ve kopan bağlantı.</summary>
public sealed class AppUpdateTests : IClassFixture<ApiFactory>, IDisposable
{
    private readonly ApiFactory _factory;
    private readonly string _server, _phone;

    public AppUpdateTests(ApiFactory factory)
    {
        _factory = factory;
        _server = Path.Combine(factory.TempDir, "android");
        _phone = Path.Combine(factory.TempDir, "telefon-" + Guid.NewGuid().ToString("N")[..6]);
        _ = factory.Server; // geçici klasör, uygulama başlarken oluşur
        if (Directory.Exists(_server)) Directory.Delete(_server, recursive: true);
    }

    public void Dispose() { if (Directory.Exists(_phone)) Directory.Delete(_phone, recursive: true); }

    private byte[] Publish(int code = 12, string version = "2.1", int size = 700_000, string? sha = null, long? claimedSize = null)
    {
        var apk = RandomNumberGenerator.GetBytes(size);
        Directory.CreateDirectory(_server);
        File.WriteAllBytes(Path.Combine(_server, AndroidAppPackage.ApkName), apk);
        File.WriteAllText(Path.Combine(_server, AndroidAppPackage.InfoName), JsonSerializer.Serialize(new
        {
            code, version, size = claimedSize ?? size, sha256 = sha ?? Convert.ToHexString(SHA256.HashData(apk)), notes = new[] { "Öğrenci listesi eklendi" }
        }));
        return apk;
    }

    private async Task<(OptikSinavApiClient Api, Connection Line)> LoginAsync(string user = "ogretmen")
    {
        var line = new Connection();
        var api = new OptikSinavApiClient(_factory.CreateDefaultClient(line), new InMemoryTokenStore());
        await api.LoginAsync(user, _factory.PasswordOf(user));
        return (api, line);
    }

    private AndroidUpdateDownload Download(OptikSinavApiClient api) =>
        new(api, _phone) { RetryDelay = TimeSpan.Zero, StallLimit = TimeSpan.FromSeconds(1) };

    [Fact]
    public async Task Phone_learns_the_new_version_and_downloads_it()
    {
        var (api, _) = await LoginAsync("ogrenci"); // öğrencinin uygulaması da güncellenir
        Assert.Null(await api.GetAndroidReleaseAsync()); // sunucuda uygulama yok

        var apk = Publish();
        var release = (await api.GetAndroidReleaseAsync())!;
        Assert.Equal((12, "2.1", (long)apk.Length), (release.Code, release.Version, release.Size));
        Assert.Equal("Öğrenci listesi eklendi", Assert.Single(release.Notes!));

        var steps = new Steps();
        var file = await Download(api).RunAsync(release, steps);
        Assert.Equal(apk, await File.ReadAllBytesAsync(file));
        Assert.EndsWith(".apk", file);
        Assert.Equal(apk.Length, steps.Last);

        // Kurulumdan vazgeçilirse dosya yeniden inmez
        steps.Last = 0;
        Assert.Equal(file, await Download(api).RunAsync(release, steps));
        Assert.Equal(0, steps.Last);

        // Sonraki sürüm inince eskisi telefonda kalmaz
        Publish(code: 13, version: "2.2");
        var next = await Download(api).RunAsync((await api.GetAndroidReleaseAsync())!);
        Assert.Equal([next], Directory.GetFiles(_phone));
    }

    [Fact]
    public async Task Broken_download_goes_on_from_where_it_stopped()
    {
        var apk = Publish();
        var (api, line) = await LoginAsync();
        var release = (await api.GetAndroidReleaseAsync())!;

        line.CutAfter = 300_000; // her bağlantı 300 bin bayttan sonra kopar
        Assert.Equal(apk, await File.ReadAllBytesAsync(await Download(api).RunAsync(release)));
        Assert.Equal(3, line.Asked.Count);
        Assert.Null(line.Asked[0]);
        Assert.All(line.Asked.Skip(1), from => Assert.InRange(from!.Value, 1, apk.Length)); // baştan değil, kaldığı yerden
    }

    [Fact]
    public async Task Silent_connection_is_given_up_and_the_downloaded_part_is_kept()
    {
        var apk = Publish();
        var (api, line) = await LoginAsync();
        var release = (await api.GetAndroidReleaseAsync())!;

        (line.CutAfter, line.Hang) = (300_000, true); // veri gelmez ama bağlantı da kapanmaz
        using (var cancel = new CancellationTokenSource())
        {
            var waiting = Download(api).RunAsync(release, new Steps { OnReport = done => { if (done >= 300_000) cancel.CancelAfter(100); } }, cancel.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting); // "İptal" hemen dinlenir
        }
        Assert.Equal(300_000, new FileInfo(Assert.Single(Directory.GetFiles(_phone))).Length);

        line.Asked.Clear();
        Assert.Equal(apk, await File.ReadAllBytesAsync(await Download(api).RunAsync(release)));
        Assert.Equal([300_000, 600_000], line.Asked);
    }

    [Fact]
    public async Task No_connection_is_reported_after_a_few_tries()
    {
        Publish();
        var (api, line) = await LoginAsync();
        var release = (await api.GetAndroidReleaseAsync())!;
        line.CutAfter = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => Download(api).RunAsync(release));
        Assert.Equal(4, line.Asked.Count);
    }

    [Fact]
    public async Task Damaged_or_mismatched_file_is_never_installed()
    {
        var (api, _) = await LoginAsync();

        Publish(sha: new string('a', 64)); // dosya, bildirilen özete uymuyor
        var release = (await api.GetAndroidReleaseAsync())!;
        Assert.Contains("bozuk", (await Assert.ThrowsAsync<ApiException>(() => Download(api).RunAsync(release))).Message);
        Assert.Empty(Directory.GetFiles(_phone));

        Publish(claimedSize: 5); // yarım kopyalanmış dosya hiç duyurulmaz
        Assert.Null(await api.GetAndroidReleaseAsync());
        Publish(sha: "../../baska");
        Assert.Null(await api.GetAndroidReleaseAsync());
        File.WriteAllText(Path.Combine(_server, AndroidAppPackage.InfoName), "{ bozuk");
        Assert.Null(await api.GetAndroidReleaseAsync());
    }

    [Fact]
    public async Task Server_that_does_not_know_updates_is_not_an_error()
    {
        Publish();
        var (api, line) = await LoginAsync();
        line.WebPage = true; // 0.13 ve öncesi: istek giriş sayfasına yönlenir, JSON yerine sayfa gelir
        Assert.Null(await api.GetAndroidReleaseAsync());
        await Assert.ThrowsAsync<ApiException>(() => api.GetMeAsync()); // başka bölümde de uygulamanın tanıdığı hata
        line.WebPage = false;
        Assert.NotNull(await api.GetAndroidReleaseAsync());
    }

    [Fact]
    public async Task Unknown_api_address_is_not_redirected_to_the_login_page()
    {
        var http = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (var path in new[] { "/api/sonraki-surumun-bolumu", "/api/exams/1/boyle/bir/sey/yok" })
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/me")).StatusCode); // var olan bölüm yine giriş ister
    }

    [Fact]
    public async Task First_install_is_on_the_account_page_but_not_inside_the_app()
    {
        var apk = Publish();
        var cookies = await (await LoginAsync()).Api.OpenWebSessionAsync();
        HttpClient Browser(bool inApp, bool signedIn = true)
        {
            var http = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
            if (signedIn) http.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies.Select(c => c.Split(';')[0])));
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Linux; Android 14) Chrome/120" + (inApp ? " " + AppBrowser.UserAgentMark + "1.8" : ""));
            return http;
        }

        Assert.Contains("/Account/AndroidApp", await Browser(inApp: false).GetStringAsync("/Account"));
        Assert.DoesNotContain("/Account/AndroidApp", await Browser(inApp: true).GetStringAsync("/Account"));

        var file = await Browser(inApp: false).GetAsync("/Account/AndroidApp");
        Assert.Equal("application/vnd.android.package-archive", file.Content.Headers.ContentType?.MediaType);
        Assert.Equal("OptikSinav-2.1.apk", file.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(apk, await file.Content.ReadAsByteArrayAsync());

        // Giriş yapmayan indiremez
        Assert.Equal(HttpStatusCode.Redirect, (await Browser(inApp: false, signedIn: false).GetAsync("/Account/AndroidApp")).StatusCode);
        foreach (var path in new[] { "/api/app/android", "/api/app/android/apk" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await Browser(inApp: false).GetAsync(path)).StatusCode);

        Directory.Delete(_server, recursive: true);
        Assert.DoesNotContain("/Account/AndroidApp", await Browser(inApp: false).GetStringAsync("/Account"));
        Assert.Equal(HttpStatusCode.NotFound, (await Browser(inApp: false).GetAsync("/Account/AndroidApp")).StatusCode);
    }

    private sealed class Steps : IProgress<long>
    {
        public long Last { get; set; }
        public Action<long>? OnReport { get; init; }
        public void Report(long value) { Last = value; OnReport?.Invoke(value); }
    }

    /// <summary>Uygulama dosyasını indiren isteklerde bağlantıyı istenen yerde koparan veya susturan ağ.</summary>
    private sealed class Connection : DelegatingHandler
    {
        public int? CutAfter { get; set; }
        public bool Hang { get; set; }
        public bool WebPage { get; set; }
        public List<long?> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (WebPage) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<!DOCTYPE html><title>Giriş Yap</title>", Encoding.UTF8, "text/html") };
            var response = await base.SendAsync(request, cancellationToken);
            if (!request.RequestUri!.AbsolutePath.EndsWith("/apk")) return response;
            Asked.Add(request.Headers.Range?.Ranges.Single().From);
            if (CutAfter is not { } limit) return response;

            var cut = new StreamContent(new CutStream(await response.Content.ReadAsByteArrayAsync(cancellationToken), limit, Hang));
            cut.Headers.ContentRange = response.Content.Headers.ContentRange;
            response.Content = cut;
            return response;
        }
    }

    private sealed class CutStream(byte[] content, int limit, bool hang) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var left = (int)Math.Min(limit, Length) - (int)Position;
            if (left > 0) return Read(buffer.Span[..Math.Min(left, buffer.Length)]);
            if (Position == Length) return 0;
            if (hang) await Task.Delay(Timeout.Infinite, CancellationToken.None); // Android akışı gibi: iptali dinlemez
            throw new IOException("Bağlantı koptu.");
        }
    }
}

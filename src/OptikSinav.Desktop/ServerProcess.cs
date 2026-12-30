using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;

namespace OptikSinav.Desktop;

/// <summary>
/// Siteyi çalıştıran sunucu (server\OptikSinav.UI.exe). Penceresiz başlatılır, çıktısı günlük dosyasına yazılır.
/// Durdurma: sunucunun girişi kapatılır, sunucu yarım işini bitirip kapanır. Uygulama çökse de giriş kapandığı için
/// sunucu arkada açık kalmaz (bkz. OptikSinav.UI DesktopHost.StopWithDesktopApp).
/// </summary>
/// <param name="sqlServer">SQL Server bağlantı bilgisi; verilmezse veri klasöründeki SQLite dosyası kullanılır.</param>
public sealed class ServerProcess(string serverFolder, DataStore data, string? sqlServer = null)
{
    private const long MaxLogBytes = 20 * 1024 * 1024;

    /// <summary>.NET'in "gereken çalışma zamanı kurulu değil" çıkış kodu. Kurulum dosyasında görülmez; .NET onun içindedir.</summary>
    private const int RuntimeMissing = unchecked((int)0x80008096);
    private Process? _process;
    private StreamWriter? _log;
    private bool _stopping;

    /// <summary>Sunucu istenmeden kapandı.</summary>
    public event Action? Crashed;

    public int Port { get; private set; }
    public bool PhoneAccess { get; private set; }
    public bool IsRunning => _process is { HasExited: false };
    public Uri Address => new($"http://localhost:{Port}/");
    public string LogFile => Path.Combine(data.LogPath, "sunucu.log");

    /// <summary>Telefon erişimi açıkken dinlenecek adres. Ortam değişkeni yalnızca denemede, ağa açmadan sınamak içindir.</summary>
    private static string PhoneBinding => Environment.GetEnvironmentVariable("OPTIKSINAV_PHONE_BIND") ?? "0.0.0.0";

    public async Task StartAsync(int preferredPort, bool phoneAccess, CancellationToken ct = default)
    {
        var exe = Path.Combine(serverFolder, "OptikSinav.UI.exe");
        await StopAsync(); // önceki çöktüyse artıkları temizlenir
        if (!File.Exists(exe)) throw new FileNotFoundException("Programın sunucu bölümü bulunamadı. Programı yeniden kurun.", exe);

        Port = LocalNetwork.FreePort(preferredPort);
        PhoneAccess = phoneAccess;
        Directory.CreateDirectory(data.LogPath);
        if (File.Exists(LogFile)) File.Move(LogFile, Path.Combine(data.LogPath, "sunucu-onceki.log"), overwrite: true);

        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = serverFolder,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        // Bilgisayarda tanımlı ASP.NET ayarları (ör. geliştirme ortamı) bu sunucuyu etkilemesin.
        foreach (var name in info.Environment.Keys.Where(k => k.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase)
                                                              || k.Equals("DOTNET_ENVIRONMENT", StringComparison.OrdinalIgnoreCase)).ToList())
            info.Environment.Remove(name);
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Desktop";
        info.Environment["ASPNETCORE_URLS"] = phoneAccess ? $"http://{PhoneBinding}:{Port}" : $"http://localhost:{Port}";
        if (phoneAccess)
        {
            // Telefonda çerçeveli kamera yalnızca https'te açılır; sunucu bu kapıyı da açar (doluysa sıradakini seçer).
            info.Environment["PhoneCamera__HttpsPort"] = "5443";
            info.Environment["PhoneCamera__CertificatePath"] = data.PhoneCertificatePath;
        }
        info.Environment["DOTNET_gcServer"] = "0"; // tek kişilik kullanım: bellekte sunucu kadar yer tutmasın
        info.Environment["Desktop__StopWithParent"] = "true";
        info.Environment["Database__Provider"] = sqlServer is null ? "Sqlite" : "SqlServer";
        info.Environment["ConnectionStrings__Sqlite"] = $"Data Source={data.DatabasePath}";
        if (sqlServer is not null) info.Environment["ConnectionStrings__SqlServer"] = sqlServer;
        info.Environment["ScanStorage__Path"] = Path.Combine(data.FilesPath, "scans");
        info.Environment["TemplateStorage__Path"] = Path.Combine(data.FilesPath, "templates");
        info.Environment["FormTemplateStorage__Path"] = Path.Combine(data.FilesPath, "form-templates");
        if (File.Exists(Path.Combine(serverFolder, "appsettings.Demo.json"))) // deneme paketi: e-posta gönderilmez, dosyaya yazılır
            info.Environment["Mail__PickupFolder"] = Path.Combine(data.Root, "Giden E-postalar");

        var log = _log = new StreamWriter(LogFile, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        void Write(string? line)
        {
            lock (log)
                if (line is not null && log.BaseStream is { CanWrite: true } s && s.Length < MaxLogBytes) log.WriteLine(line);
        }

        _stopping = false;
        var process = _process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Write(e.Data);
        process.ErrorDataReceived += (_, e) => Write(e.Data);
        var ready = false;
        process.Exited += (_, _) => { if (!_stopping && ready) Crashed?.Invoke(); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await WaitUntilReadyAsync(process, ct);
            ready = true;
        }
        catch
        {
            await StopAsync();
            throw;
        }
    }

    private async Task WaitUntilReadyAsync(Process process, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(90))
        {
            if (process.HasExited) throw new InvalidOperationException(ExitReason(process.ExitCode));
            try
            {
                using var response = await http.GetAsync(new Uri(Address, "Account/Login"), ct);
                if ((int)response.StatusCode < 500) return;
            }
            catch (HttpRequestException) { } // henüz dinlemiyor
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            await Task.Delay(150, ct);
        }
        throw new TimeoutException("Sunucu 90 saniyede açılmadı.");
    }

    private string ExitReason(int code) =>
        code == RuntimeMissing ? "Bu bilgisayarda ASP.NET Core 10 çalışma zamanı yok. .NET 10 SDK'yı kurun."
        : sqlServer is not null ? "SQL Server'a bağlanılamadı. SQL Server'ın çalıştığını ve sunucu adının doğru olduğunu denetleyin; ayrıntı günlüktedir."
        : "Sunucu başlatılamadı.";

    public async Task StopAsync()
    {
        if (_process is not { } process) return;
        _stopping = true;
        _process = null;
        if (!process.HasExited)
        {
            try { process.StandardInput.Close(); } catch (IOException) { } // zaten kapanıyor
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
        process.Dispose();
        if (_log is { } log) lock (log) log.Dispose();
        _log = null;
    }
}

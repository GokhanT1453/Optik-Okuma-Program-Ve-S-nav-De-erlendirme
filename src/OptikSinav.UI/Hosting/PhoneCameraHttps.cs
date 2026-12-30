using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OptikSinav.UI.Hosting;

/// <summary>Telefonda çerçeveli kameranın açılabildiği https kapısı; kapalıysa null.</summary>
public sealed record PhoneCameraAddress(int? HttpsPort);

/// <summary>
/// Telefon tarayıcıları, üzerine çerçeve çizilebilen canlı kamerayı yalnızca https sayfalarda açar. Sunucu yerel ağa http ile
/// açıldığında ("lan" profili ve masaüstü uygulaması) yanına, sertifikasını kendi ürettiği ikinci bir kapı eklenir.
/// http adresi aynen çalışmaya devam eder. Sertifikayı bilinen bir kurum vermediği için telefon ilk girişte uyarı gösterir.
/// "PhoneCamera:HttpsPort" verilmezse hiçbir şey değişmez.
/// </summary>
public static class PhoneCameraHttps
{
    public static PhoneCameraAddress AddPhoneCameraAddress(this WebApplicationBuilder builder)
    {
        var address = new PhoneCameraAddress(OpenPort(builder));
        builder.Services.AddSingleton(address);
        return address;
    }

    private static int? OpenPort(WebApplicationBuilder builder)
    {
        if (builder.Configuration.GetValue<int?>("PhoneCamera:HttpsPort") is not { } preferred) return null;
        var urls = (builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (urls.Select(BindingAddress.Parse).FirstOrDefault(a => a.Scheme == Uri.UriSchemeHttp) is not { } http) return null;

        // Terminalden açılan sunucu ile masaüstü uygulaması aynı anda çalışabilir: kapı doluysa sıradaki boş olan kullanılır.
        var used = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).Append(http.Port).ToHashSet();
        var port = Enumerable.Range(preferred, 50).First(p => !used.Contains(p));

        var file = builder.Configuration["PhoneCamera:CertificatePath"] is { Length: > 0 } path
            ? path
            : Path.Combine(builder.Environment.ContentRootPath, "App_Data", "telefon-https.pfx");
        var certificate = LoadOrCreate(file);
        builder.WebHost.UseUrls([.. urls, $"https://{http.Host}:{port}"]);
        builder.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(o => o.ServerCertificate = certificate));
        return port;
    }

    /// <summary>
    /// Sertifika dosyada saklanır; her açılışta yenisi üretilseydi telefon her seferinde yeniden uyarırdı. Dosya yoksa,
    /// bozuksa veya süresi bir aydan az kaldıysa yenisi üretilir.
    /// </summary>
    public static X509Certificate2 LoadOrCreate(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                var saved = X509CertificateLoader.LoadPkcs12FromFile(file, null);
                if (saved.NotAfter > DateTime.Now.AddDays(30)) return saved;
                saved.Dispose();
            }
        }
        catch (CryptographicException) { } // bozuk dosya: yenisi yazılır

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllBytes(file, Create());
        return X509CertificateLoader.LoadPkcs12FromFile(file, null);
    }

    private static byte[] Create()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Optik Sinav (yerel ag)", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        var computer = Dns.GetHostName();
        foreach (var name in new[] { "localhost", computer, computer + ".local" }) names.AddDnsName(name);
        names.AddIpAddress(IPAddress.Loopback);
        foreach (var ip in LocalAddresses()) names.AddIpAddress(ip);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // sunucu kimliği
        var now = DateTimeOffset.Now;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(800)); // iPhone 825 günden uzununu kabul etmez
        return certificate.Export(X509ContentType.Pfx);
    }

    private static IEnumerable<IPAddress> LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            .Distinct();
}

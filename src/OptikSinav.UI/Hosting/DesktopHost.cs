using System.Net;
using System.Text;

namespace OptikSinav.UI.Hosting;

/// <summary>
/// Sunucunun masaüstü uygulamasının (OptikSinav.Desktop) içinde çalıştığı kip. Uygulama sunucuyu "Desktop" ortamında ve
/// yalnızca bu bilgisayara (istenirse yerel ağa) açık olarak başlatır. Geliştirme ortamından farkı: demo hesap ve demo ders
/// oluşturulmaz (deneme paketi dışında), hata ayrıntısı gösterilmez. Üretimden farkı: HTTPS istenmez, veritabanı
/// kendiliğinden güncellenir.
/// </summary>
public static class DesktopHost
{
    public const string EnvironmentName = "Desktop";

    public static bool IsDesktop(this IHostEnvironment env) => env.IsEnvironment(EnvironmentName);

    private static bool StartedByApp(IHostEnvironment env, IConfiguration config) => env.IsDesktop() && config.GetValue("Desktop:StopWithParent", false);

    /// <summary>
    /// Günlük, uygulamanın okuduğu çıktıya UTF-8 yazılır; kayıt düzeni kurulmadan önce çağrılmalıdır. Deneme paketinde
    /// "appsettings.Demo.json" bulunur ("SeedUsers": boş veritabanında açılacak hazır hesaplar); asıl programda yoktur.
    /// </summary>
    public static void PrepareForDesktopApp(this WebApplicationBuilder builder)
    {
        if (StartedByApp(builder.Environment, builder.Configuration)) Console.OutputEncoding = Encoding.UTF8;
        if (builder.Environment.IsDesktop()) builder.Configuration.AddJsonFile("appsettings.Demo.json", optional: true, reloadOnChange: false);
    }

    /// <summary>
    /// İlk yönetici hesabı yalnızca sunucunun çalıştığı bilgisayardan açılabilir; ağdaki veya internetteki başka biri önce
    /// davranamasın. Tünelden gelen istek, adresi bildirilmemiş olsa bile bu bilgisayardan sayılmaz.
    /// </summary>
    public static bool IsFromThisComputer(this HttpContext http) =>
        http.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip) && !http.CameThroughTunnel();

    /// <summary>Sitenin bu bilgisayardaki adresi. İstekte yazan addan değil, bağlanılan kapıdan bulunur; dışarıdan değiştirilemez.</summary>
    public static string LocalAddress(this HttpContext http) =>
        $"{(http.CameThroughTunnel() ? "http" : http.Request.Scheme)}://localhost:{http.Connection.LocalPort}";

    /// <summary>
    /// Uygulama kapanınca (veya çökünce) sunucunun girişi kapanır; sunucu da işlerini bitirip kapanır, arkada açık kalmaz.
    /// </summary>
    public static void StopWithDesktopApp(this WebApplication app)
    {
        if (!StartedByApp(app.Environment, app.Configuration)) return;
        new Thread(() =>
        {
            while (Console.In.ReadLine() is not null) { }
            app.Lifetime.StopApplication();
        }) { IsBackground = true, Name = "Masaüstü uygulamasını izle" }.Start();
    }
}

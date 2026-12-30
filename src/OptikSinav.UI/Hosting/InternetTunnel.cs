using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.HttpOverrides;

namespace OptikSinav.UI.Hosting;

/// <summary>
/// Sunucu internete, aynı bilgisayarda çalışan bir tünel programıyla (ör. Tailscale Funnel) açılabilir. Tünel ziyaretçiyi
/// https ile karşılar, isteği sunucuya bu bilgisayardan http ile iletir; ziyaretçinin gerçek adresini ve https kullandığını
/// X-Forwarded-For ve X-Forwarded-Proto başlıklarıyla bildirir. Bu bilgiler kullanılmasaydı internetten gelen herkes "bu
/// bilgisayar" sayılır, giriş denemesi sınırı ortak olur ve yönlendirmeler çalışmayan http adresine giderdi.
/// </summary>
public static class InternetTunnel
{
    /// <summary>
    /// Başlıklara yalnızca istek bu bilgisayardan geldiyse güvenilir (ASP.NET Core varsayılanı); ağdaki bir cihaz kendini
    /// başka bir adres gibi gösteremez. Diğer bütün ara katmanlardan önce çağrılmalıdır.
    /// </summary>
    public static void UseInternetTunnel(this WebApplication app)
    {
        app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        });

        // Geliştirme sunucusunda (terminalden açılan) şifreleri kaynak kodda yazan demo hesaplar vardır. Tünel açıkken masaüstü
        // uygulaması yerine o çalışırsa bu hesaplar internete açılmış olurdu.
        if (app.Environment.IsDevelopment())
            app.Use((http, next) =>
            {
                if (!http.CameThroughTunnel()) return next(http);
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                http.Response.ContentType = "text/plain; charset=utf-8";
                return http.Response.WriteAsync("Terminalden açılan geliştirme sunucusu internetten kullanılamaz (demo hesaplar içerir). Bilgisayarda bunu kapatıp Optik Sınav masaüstü uygulamasını açın.");
            });

        // Masaüstünde çerezler http'de de geçerlidir (bkz. Program.cs). Tünelin adresi yalnızca https olduğu için orada
        // verilen çerezler "yalnızca https" diye işaretlenir ve şifresiz bağlantıda hiç gönderilmez.
        app.UseCookiePolicy(new CookiePolicyOptions
        {
            OnAppendCookie = c => { if (c.Context.CameThroughTunnel() && c.Context.Request.IsHttps) c.CookieOptions.Secure = true; }
        });
    }

    /// <summary>İstek tünelden mi geldi? Başlıklar uygulanınca ASP.NET Core ilk bağlantının türünü bu başlıkta saklar.</summary>
    public static bool CameThroughTunnel(this HttpContext http) =>
        http.Request.Headers.ContainsKey(ForwardedHeadersDefaults.XOriginalProtoHeaderName);

    /// <summary>
    /// Eski sürümlerde ve deneme paketinde yazılı olan demo şifrelerin SHA-256 özetleri. Terminalden açılan sistemin verisi
    /// masaüstüne aktarıldıysa bu hesaplar da gelmiştir ve şifreleri gizli değildir. Şifrelerin kendisi depoda bulunmaz;
    /// testler çalışırken ürettikleri şifrelerin özetini buraya ekler.
    /// </summary>
    internal static ImmutableHashSet<string> DemoPasswords =
    [
        "6CB25B4A078355596AFF0CCDD699596770E9B72A991343601E6CA11465F1B1A2",
        "E62486DEE917177CDAFC9B2F40C72186539B391406B63EC1B472191659D62063",
        "7C1B0453885DA04A832B6FCBE9C31E62E51AAAE14991EFA95B12860D2C733742",
        "3A5D93448CE27DC47C8E4A8D13AB01C18D912E1C0C675FD7A3340A9ED0DA48DC"
    ];

    public const string DemoPasswordMessage =
        "Bu hesap hâlâ demo şifresini kullandığı için internetten açılamaz. Önce bilgisayardaki programda bu hesapla girip Hesabım sayfasından şifresini değiştirin.";

    public const string KnownPasswordMessage = "Bu şifre programın kaynak kodunda yazıyor. Başka bir şifre seçin.";

    /// <summary>Kaynak kodda yazan şifrelerden biri mi? Kullanıcı şifresini bunlardan birine çeviremez.</summary>
    public static bool IsDemoPassword(string password) => DemoPasswords.Contains(HashOf(password));

    internal static string HashOf(string password) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));

    /// <summary>Bilinen bir demo şifresiyle internetten giriş deneniyor mu? Aynı ağda ve bilgisayarın kendisinde giriş serbesttir.</summary>
    public static bool IsDemoPasswordFromInternet(this HttpContext http, string password) =>
        http.CameThroughTunnel() && IsDemoPassword(password);
}

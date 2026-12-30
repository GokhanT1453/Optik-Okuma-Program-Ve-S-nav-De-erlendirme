using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.UI.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.PrepareForDesktopApp();
var phoneCamera = builder.AddPhoneCameraAddress(); // "PhoneCamera:HttpsPort" verildiyse telefona https kapısı da açılır

// Geliştirmede ve masaüstü uygulamasında site hem http hem https ile açılabilir. Orada çerezler "yalnızca https" diye
// işaretlenmez: işaretlenseydi telefonda https'ten sonra http adresine dönen kullanıcı bir daha giriş yapamazdı (tarayıcı,
// işaretli çerezin http'den değiştirilmesine izin vermez). Üretimde çerezler yalnızca HTTPS ile gönderilir.
var cookieSecurePolicy = builder.Environment.IsDevelopment() || builder.Environment.IsDesktop()
    ? CookieSecurePolicy.None
    : CookieSecurePolicy.Always;

// ---------------------------------------------------------------------------
// 1) İş katmanı ve onun kullandığı veritabanı: "Database:Provider" = Sqlite | SqlServer
// ---------------------------------------------------------------------------
var provider = builder.Configuration["Database:Provider"] ?? "Sqlite";
var connectionString = builder.Configuration.GetConnectionString(provider)
    ?? throw new InvalidOperationException($"'{provider}' bağlantı dizesi bulunamadı.");

builder.Services.AddOptikSinavServices(provider, connectionString);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<ICurrentUser, CurrentUser>();
builder.Services.AddSingleton<ISecretProtector, SecretProtector>();
builder.Services.AddSingleton(sp => BusinessBoundary.StorageFoldersOf(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IWebHostEnvironment>()));
builder.Services.AddSingleton(sp => BusinessBoundary.MailOptionsOf(sp.GetRequiredService<IConfiguration>()));

// ---------------------------------------------------------------------------
// 2) ASP.NET Core Identity ve oturumlar. Şifre kuralları: PasswordRules; oturum süresi: SessionService
// ---------------------------------------------------------------------------
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        // Kaba kuvvet koruması: 5 hatalı denemede hesap 15 dk kilitlenir.
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;

        options.SignIn.RequireConfirmedAccount = false; // Kullanıcıları yönetici oluşturur.
    })
    .AddOptikSinavAccounts()
    .AddDefaultTokenProviders();
builder.Services.AddScoped<AccountSignIn>();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "OptikSinav.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
    options.Cookie.SameSite = SameSiteMode.Lax;
    // 15 dakikalık süreyi sunucudaki oturum kaydı tutar. Çerezin kendi süresi bilerek uzundur: ASP.NET Core çerezi ancak
    // süresinin yarısı geçince yeniler; 15 dakika olsaydı çalışan kullanıcının oturumu da 8. dakikada kapanabilirdi.
    options.ExpireTimeSpan = TimeSpan.FromHours(12);
    options.SlidingExpiration = true;
    options.Events.OnValidatePrincipal = SessionGuard.ValidateCookieAsync;
    options.Events.OnRedirectToLogin = SessionGuard.RedirectToLoginAsync;
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
});

// Mobil uygulama için bearer token (ASP.NET Core Identity'nin yerleşik token'ı; ayrı JWT anahtarı gerektirmez).
// Token'lar da sunucudaki oturum kaydına bağlıdır: 15 dakika işlem yapılmayınca ikisi de geçersizdir.
builder.Services.AddAuthentication()
    .AddBearerToken(IdentityConstants.BearerScheme, options =>
    {
        options.BearerTokenExpiration = TimeSpan.FromHours(1);
        options.RefreshTokenExpiration = TimeSpan.FromHours(12);
    });

// Güvenlik damgası değişen hesabın (şifre, rol) eski çerezi en geç 5 dk içinde geçersiz olur; oturum kaydı ise hemen kapatılır.
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(5));

// ---------------------------------------------------------------------------
// 3) Yetkilendirme: varsayılan olarak her sayfa giriş ister + yetki matrisi politikaları
// ---------------------------------------------------------------------------
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(AppPolicies.KullaniciYonetimi, p => p.RequireRole(AppRoles.Yonetici))
    .AddPolicy(AppPolicies.DersSinavYonetimi, p => p.RequireRole(AppRoles.OgretimElemani))
    .AddPolicy(AppPolicies.Okutma, p => p.RequireRole(AppRoles.OgretimElemani, AppRoles.KontrolGorevlisi))
    .AddPolicy(AppPolicies.RaporGoruntuleme, p => p.RequireRole(AppRoles.OnCourses))
    .AddPolicy(AppPolicies.DersGoruntuleme, p => p.RequireRole([AppRoles.Yonetici, .. AppRoles.OnCourses]))
    .AddPolicy(AppPolicies.KendiSonuclari, p => p.RequireRole(AppRoles.Ogrenci));

// ---------------------------------------------------------------------------
// 4) MVC + CSRF koruması
// ---------------------------------------------------------------------------
builder.Services.AddControllersWithViews(options =>
    {
        options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
        options.Filters.Add<AccountStateFilter>(); // geçici şifre önce değiştirilir; telefonun oturumu denetlenir
        options.Filters.Add<InstitutionRequiredFilter>(); // yönetici önce kurumunu seçer
    });

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "OptikSinav.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
});
builder.Services.Configure<CookieTempDataProviderOptions>(o => o.Cookie.SecurePolicy = cookieSecurePolicy);

// ---------------------------------------------------------------------------
// 5) Telefon uygulaması: içinden dosya indirme ve kurulum dosyası
// ---------------------------------------------------------------------------
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PhoneAppDownloads>();
builder.Services.AddSingleton<AndroidAppPackage>();

// ---------------------------------------------------------------------------
// 6) Hız sınırlama: aynı IP'den dakikada en fazla 10 giriş veya şifre yenileme denemesi
// ---------------------------------------------------------------------------
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
        await context.HttpContext.Response.WriteAsync(
            "Çok fazla deneme yapıldı. Lütfen bir dakika sonra tekrar deneyin.", token);
    };
    options.AddPolicy("login", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

if (IdentityConstants.BearerScheme != OptikSinav.UI.Controllers.Api.ApiAuth.Scheme)
    throw new InvalidOperationException("ApiAuth.Scheme, IdentityConstants.BearerScheme ile aynı olmalıdır.");

var app = builder.Build();

// Geliştirmede ve masaüstü uygulamasında bekleyen migration'lar otomatik uygulanır; üretimde kontrollü uygulanmalıdır.
// Demo veriler üretimde ASLA oluşturulmaz; masaüstünde yalnızca deneme paketinde ve veritabanı boşken oluşturulur.
var demoUsers = app.Configuration.GetSection("SeedUsers").Get<List<SeedUserOptions>>();
await DbSeeder.SeedAsync(app.Services,
    app.Environment.IsDevelopment() ? DatabaseUpgrade.Automatic
        : app.Environment.IsDesktop() ? DatabaseUpgrade.AutomaticWithBackup
        : DatabaseUpgrade.Manual,
    app.Environment.IsDevelopment() ? demoUsers ?? [] : app.Environment.IsDesktop() ? demoUsers : null,
    onlyInEmptyDatabase: app.Environment.IsDesktop());

app.UseInternetTunnel(); // internetten gelen ziyaretçinin gerçek adresi ve https bilgisi; hepsinden önce olmalı

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}

// Masaüstü uygulamasında ve telefona https kapısı açılan yerel ağ kullanımında http adresi olduğu gibi çalışır.
if (!app.Environment.IsDesktop() && phoneCamera.HttpsPort is null)
{
    if (!app.Environment.IsDevelopment()) app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseRouting();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

// Statik dosyalar giriş yapmadan da erişilebilir olmalı (login sayfasının stilleri için).
app.MapStaticAssets().AllowAnonymous();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

// Tanınmayan API adresi giriş sayfasına yönlendirilmez: bu sunucudan yeni bir uygulama, bölümün burada olmadığını böyle anlar.
app.MapFallback("/api/{**path}", () => Results.NotFound()).AllowAnonymous();

app.StopWithDesktopApp();
app.Run();

// Entegrasyon testlerinin (WebApplicationFactory) uygulamayı başlatabilmesi için.
public partial class Program;

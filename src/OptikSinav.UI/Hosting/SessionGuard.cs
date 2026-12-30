using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using OptikSinav.BLL;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.UI.Controllers.Api;

namespace OptikSinav.UI.Hosting;

/// <summary>Bu istek kullanıcının işlemi değildir, oturumun süresini uzatmaz (ör. kalan süreyi soran betik).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NotActivityAttribute : Attribute;

/// <summary>Şifresi hâlâ geçici olan kullanıcıya da açıktır.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class OpenWithTemporaryPasswordAttribute : Attribute;

/// <summary>
/// Her istekte oturumun sunucudaki kaydına bakılması (<see cref="SessionService"/>). Oturum numarası tarayıcıda çerezin
/// içinde, telefonda API anahtarının içinde taşınır; ikisi de şifreli olduğu için değiştirilemez.
/// </summary>
public static class SessionGuard
{
    internal const string Key = "OptikSinav.Oturum";
    private static readonly object StateKey = new(), IdleKey = new();

    /// <summary>İsteği yapan kullanıcının oturumu; giriş yapılmamışsa null.</summary>
    public static SessionState? CurrentSession(this HttpContext http) => http.Items[StateKey] as SessionState;

    /// <summary>Kalan süre, saniye olarak.</summary>
    public static int SecondsLeft(this HttpContext http) => (int)Math.Ceiling(http.CurrentSession()?.Left.TotalSeconds ?? 0);

    internal static void SetSession(this HttpContext http, SessionState state) => http.Items[StateKey] = state;

    /// <summary>Sayfa isteklerinde çerezin bağlı olduğu oturum hâlâ açık mı? Değilse kullanıcı giriş yapmamış sayılır.</summary>
    public static async Task ValidateCookieAsync(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        if (http.GetEndpoint()?.Metadata is { } metadata && metadata.GetMetadata<ControllerActionDescriptor>() is not null) // stil ve betik dosyaları için bakılmaz
        {
            context.Properties.Items.TryGetValue(Key, out var id);
            var (state, idle) = await http.RequestServices.GetRequiredService<SessionService>().CheckAsync(id, activity: metadata.GetMetadata<NotActivityAttribute>() is null);
            if (state is null)
            {
                if (idle) http.Items[IdleKey] = true;
                context.RejectPrincipal();
                await http.SignOutAsync(IdentityConstants.ApplicationScheme);
                return;
            }
            http.SetSession(state);
        }
        await SecurityStampValidator.ValidatePrincipalAsync(context);
    }

    /// <summary>İşlem yapılmadığı için kapanan oturumda giriş sayfası nedenini yazar.</summary>
    public static Task RedirectToLoginAsync(RedirectContext<CookieAuthenticationOptions> context)
    {
        var closed = context.HttpContext.Items.ContainsKey(IdleKey);
        context.Response.Redirect(context.RedirectUri + (closed ? (context.RedirectUri.Contains('?') ? "&" : "?") + "oturum=kapandi" : ""));
        return Task.CompletedTask;
    }
}

/// <summary>
/// Giriş yapmış kullanıcının isteğinden önce: telefonun oturumu hâlâ açık mı ve kullanıcı geçici şifresini değiştirdi mi?
/// Değiştirmediyse sitede şifre sayfası açılır, API 403 döner.
/// </summary>
public class AccountStateFilter(SessionService sessions) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor action || action.EndpointMetadata.OfType<IAllowAnonymous>().Any()) return;
        var http = context.HttpContext;
        var isApi = action.ControllerTypeInfo.IsSubclassOf(typeof(ApiControllerBase));
        if (isApi)
        {
            var (state, _) = await sessions.CheckAsync(http.User.FindFirstValue(SessionGuard.Key));
            if (state is null)
            {
                context.Result = new UnauthorizedObjectResult(new OperationResponse("Error", "Oturum süresi doldu. Lütfen tekrar giriş yapın."));
                return;
            }
            http.SetSession(state);
        }

        if (http.CurrentSession() is not { MustChangePassword: true } || action.EndpointMetadata.OfType<OpenWithTemporaryPasswordAttribute>().Any()) return;
        context.Result = isApi
            ? new ObjectResult(new OperationResponse("Error", "Size verilen şifre geçici. Önce kendi şifrenizi belirleyin.")) { StatusCode = StatusCodes.Status403Forbidden }
            : new RedirectToActionResult("Index", "Account", null, fragment: "sifre");
    }
}

/// <summary>Oturum açma ve kullanıcının kendi şifresini değiştirmesi; site ve API aynı kuralları kullanır.</summary>
public class AccountSignIn(SignInManager<ApplicationUser> signIn, SessionService sessions, AccountService accounts)
{
    /// <summary>Sitede oturum açar.</summary>
    /// <param name="session">Telefon uygulamasının içindeki site, uygulamanın kendi oturumunu paylaşır.</param>
    public async Task OpenWebAsync(ApplicationUser user, string? session = null)
    {
        signIn.AuthenticationScheme = IdentityConstants.ApplicationScheme;
        var properties = new AuthenticationProperties();
        properties.Items[SessionGuard.Key] = session ?? await sessions.StartAsync(user, SessionKind.Web);
        await signIn.SignInAsync(user, properties);
    }

    /// <summary>Telefon uygulamasına anahtar verir; yanıtın gövdesine yazılır.</summary>
    /// <param name="session">Sürdürülecek oturum; yeni girişte null.</param>
    public async Task OpenPhoneAsync(ApplicationUser user, string? session = null)
    {
        signIn.AuthenticationScheme = IdentityConstants.BearerScheme;
        await signIn.SignInWithClaimsAsync(user, isPersistent: false, [new Claim(SessionGuard.Key, session ?? await sessions.StartAsync(user, SessionKind.Telefon))]);
    }

    /// <summary>Hatalı denemeler girişteki gibi sayılır ve hesabı kilitler.</summary>
    /// <returns>Şifre doğruysa null.</returns>
    public async Task<string?> CurrentPasswordProblemAsync(ApplicationUser user, string password)
    {
        var check = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        return check.IsLockedOut ? "Şimdiki şifre çok kez yanlış yazıldı. Lütfen 15 dakika sonra tekrar deneyin."
            : check.Succeeded ? null : "Şimdiki şifreniz bu değil.";
    }

    /// <summary>Şimdiki şifre doğrulandıktan sonra çağrılır. Diğer cihazlardaki oturumlar kapanır.</summary>
    /// <returns>Yeni şifrenin hataları; değiştiyse boş.</returns>
    public async Task<IReadOnlyList<string>> ChangePasswordAsync(ApplicationUser user, string current, string next, string? keepSession) =>
        next == current ? ["Yeni şifre, şimdiki şifreyle aynı olamaz."]
        : InternetTunnel.IsDemoPassword(next) ? [InternetTunnel.KnownPasswordMessage]
        : await accounts.ChangePasswordAsync(user, current, next, keepSession);
}

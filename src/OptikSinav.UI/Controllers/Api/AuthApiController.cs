using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.BLL;
using OptikSinav.UI.Hosting;

namespace OptikSinav.UI.Controllers.Api;

/// <summary>
/// Mobil uygulama girişi. Web girişindeki güvenlik kuralları aynen geçerlidir (hesap kilidi, hız sınırı,
/// tek tip hata mesajı, pasif kullanıcı engeli). Herkese açık kayıt uç noktası YOKTUR.
/// </summary>
[Route("api/auth")]
public class AuthApiController(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    IOptionsMonitor<BearerTokenOptions> bearerOptions,
    IAuthorizationService authorization,
    AccountService accounts,
    AccountSignIn accountSignIn,
    SessionService sessions) : ApiControllerBase
{
    private const string InvalidLogin = "Kullanıcı adı/e-posta veya şifre hatalı.";

    /// <summary>Başarılı girişte yanıt gövdesi: { tokenType, accessToken, expiresIn, refreshToken }.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var input = request.UserName.Trim();
        var user = input.Contains('@') ? await userManager.FindByEmailAsync(input) : await userManager.FindByNameAsync(input);
        if (user is null)
        {
            userManager.PasswordHasher.HashPassword(new ApplicationUser(), request.Password);
            return Unauthorized(Error(InvalidLogin));
        }

        var result = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (result.IsLockedOut)
            return Unauthorized(Error("Çok sayıda başarısız deneme nedeniyle hesabınız 15 dakika kilitlendi."));
        if (!result.Succeeded || !user.IsActive)
            return Unauthorized(Error(InvalidLogin));
        if (HttpContext.IsDemoPasswordFromInternet(request.Password))
            return StatusCode(StatusCodes.Status403Forbidden, Error(InternetTunnel.DemoPasswordMessage));
        if ((await userManager.GetRolesAsync(user)).Count == 0)
            return StatusCode(StatusCodes.Status403Forbidden, Error("Hesabınıza rol tanımlanmamış."));

        await accounts.RecordSignInAsync(user, "MobilGirisYapildi");
        await accountSignIn.OpenPhoneAsync(user);
        return new EmptyResult();
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IActionResult> Refresh(RefreshRequest request)
    {
        var protector = bearerOptions.Get(IdentityConstants.BearerScheme).RefreshTokenProtector;
        var ticket = protector.Unprotect(request.RefreshToken);

        // Oturumu kapanmış, güvenlik damgası değişmiş (şifre/rol değişikliği) veya pasifleştirilmiş kullanıcı yenileyemez.
        if (ticket?.Properties.ExpiresUtc is not { } expires
            || DateTimeOffset.UtcNow >= expires
            || (await sessions.CheckAsync(ticket.Principal.FindFirstValue(SessionGuard.Key))).State is not { } session
            || await signInManager.ValidateSecurityStampAsync(ticket.Principal) is not { } user
            || !user.IsActive)
        {
            return Unauthorized(Error("Oturum süresi doldu. Lütfen tekrar giriş yapın."));
        }

        await accountSignIn.OpenPhoneAsync(user, session.Id);
        return new EmptyResult();
    }

    /// <summary>Çıkış: telefondaki anahtar sunucuda da geçersiz olur.</summary>
    [HttpPost("logout")]
    [OpenWithTemporaryPassword]
    public async Task<IActionResult> Logout()
    {
        await sessions.EndAsync(HttpContext.CurrentSession()!.Id, SessionEnd.Cikis);
        return NoContent();
    }

    /// <summary>
    /// Kullanıcının kendi şifresini değiştirmesi; kurallar sitedekiyle aynıdır. Eski anahtar geçersiz olduğu için yanıtta,
    /// girişteki gibi, yeni anahtar döner.
    /// </summary>
    [HttpPost("change-password")]
    [OpenWithTemporaryPassword]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        if (await signInManager.ValidateSecurityStampAsync(User) is not { IsActive: true } user)
            return Unauthorized(Error("Oturum süresi doldu. Lütfen tekrar giriş yapın."));
        if (await accountSignIn.CurrentPasswordProblemAsync(user, request.CurrentPassword) is { } wrong) return BadRequest(Error(wrong));

        var session = HttpContext.CurrentSession()!.Id;
        var problems = await accountSignIn.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword, session);
        if (problems.Count > 0) return BadRequest(Error(string.Join(" ", problems)));
        await accountSignIn.OpenPhoneAsync(user, session);
        return new EmptyResult();
    }

    /// <summary>
    /// Uygulamadaki kullanıcı için site oturumu (çerez) açar: uygulama panel, rapor gibi site sayfalarını kendi içinde
    /// gösterir. Token'ın güvenlik damgası denetlenir; şifresi veya rolü değişen kullanıcı eski token'la oturum açamaz.
    /// Geçici şifreyle de açılır: şifre değiştirme sayfasını uygulama böyle gösterir, diğer sayfaları site kapalı tutar.
    /// </summary>
    [HttpPost("web-session")]
    [OpenWithTemporaryPassword]
    public async Task<IActionResult> WebSession()
    {
        if (await signInManager.ValidateSecurityStampAsync(User) is not { IsActive: true } user)
            return Unauthorized(Error("Oturum süresi doldu. Lütfen tekrar giriş yapın."));

        await accountSignIn.OpenWebAsync(user, HttpContext.CurrentSession()!.Id);
        return NoContent();
    }

    /// <summary>Şifresi geçici olan kullanıcıya hiçbir bölüm bildirilmez; uygulama yalnızca şifre sayfasını açan sekmeyi gösterir.</summary>
    [HttpGet("~/api/me")]
    [OpenWithTemporaryPassword]
    public async Task<ActionResult<MeResponse>> Me()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null || !user.IsActive) return Unauthorized();

        var roles = await userManager.GetRolesAsync(user);
        var locked = HttpContext.CurrentSession()!.MustChangePassword;
        return new MeResponse(user.UserName!, user.FullName, roles.Select(AppRoles.DisplayName).ToList(),
            CanApprove: roles.Contains(AppRoles.OgretimElemani),
            Menu: new AppMenu(
                Exams: await AllowedAsync(AppPolicies.Okutma),
                Reports: await AllowedAsync(AppPolicies.RaporGoruntuleme),
                ManageExams: await AllowedAsync(AppPolicies.DersSinavYonetimi),
                Users: await AllowedAsync(AppPolicies.KullaniciYonetimi),
                AuditLogs: await AllowedAsync(AppPolicies.KullaniciYonetimi),
                Courses: await AllowedAsync(AppPolicies.DersGoruntuleme),
                OwnResults: await AllowedAsync(AppPolicies.KendiSonuclari)));

        async Task<bool> AllowedAsync(string policy) => !locked && (await authorization.AuthorizeAsync(User, policy)).Succeeded;
    }
}

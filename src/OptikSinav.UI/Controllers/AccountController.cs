using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OptikSinav.Entities;
using OptikSinav.BLL;
using OptikSinav.UI.ViewModels;
using OptikSinav.UI.Hosting;

namespace OptikSinav.UI.Controllers;

// [AllowAnonymous] sınıfa değil, yalnızca herkese açık aksiyonlara eklenir; aksi halde Logout'taki [Authorize] geçersiz kalırdı.
public class AccountController(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    AccountService accounts,
    AccountSignIn accountSignIn,
    SessionService sessions,
    PasswordResetService resets,
    MailService mail,
    IWebHostEnvironment env,
    ILogger<AccountController> logger) : AppController
{
    // Kullanıcı adı mı şifre mi hatalı AYIRT EDİLMEZ (kullanıcı tespiti / user enumeration önlemi).
    private const string InvalidLoginMessage = "Kullanıcı adı/e-posta veya şifre hatalı.";

    /// <param name="oturum">"kapandi": oturum, işlem yapılmadığı için kapandı.</param>
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Login(string? returnUrl = null, string? oturum = null)
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectToAction("Index", "Home");

        if (await SetupController.IsNeededAsync(HttpContext, env, accounts)) // masaüstü uygulamasının ilk açılışı
            return RedirectToAction("Index", "Setup");

        return View(new LoginViewModel { ReturnUrl = returnUrl, SessionClosed = oturum == "kapandi" });
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        var input = model.UserNameOrEmail.Trim();
        var user = input.Contains('@')
            ? await userManager.FindByEmailAsync(input)
            : await userManager.FindByNameAsync(input);

        if (user is null)
        {
            // Zamanlama saldırısını zorlaştırmak için kullanıcı yoksa da parola hash'i hesaplanır.
            userManager.PasswordHasher.HashPassword(new ApplicationUser(), model.Password);
            return LoginFailed(model);
        }

        // lockoutOnFailure: true → hatalı denemeler sayılır, limit aşılınca hesap kilitlenir.
        var result = await signInManager.CheckPasswordSignInAsync(user, model.Password, lockoutOnFailure: true);

        if (result.IsLockedOut)
        {
            logger.LogWarning("Kilitli hesaba giriş denemesi: {UserId}", user.Id);
            ModelState.AddModelError(string.Empty,
                "Çok sayıda başarısız deneme nedeniyle hesabınız geçici olarak kilitlendi. Lütfen 15 dakika sonra tekrar deneyin.");
            return View(model);
        }

        if (!result.Succeeded || !user.IsActive)
            return LoginFailed(model);

        if (HttpContext.IsDemoPasswordFromInternet(model.Password))
        {
            ModelState.AddModelError(string.Empty, InternetTunnel.DemoPasswordMessage);
            return View(model);
        }

        if ((await userManager.GetRolesAsync(user)).Count == 0)
        {
            ModelState.AddModelError(string.Empty, "Hesabınıza henüz bir rol tanımlanmamış. Lütfen sistem yöneticinize başvurun.");
            return View(model);
        }

        await accountSignIn.OpenWebAsync(user);
        await accounts.RecordSignInAsync(user, "GirisYapildi");

        // Açık yönlendirme (open redirect) koruması.
        if (!string.IsNullOrEmpty(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
            return LocalRedirect(model.ReturnUrl);

        return RedirectToAction("Index", "Home");
    }

    // Çıkış POST ile yapılır: GET olsaydı başka bir site <img src="/Account/Logout"> ile oturumu kapatabilirdi.
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [OpenWithTemporaryPassword]
    public async Task<IActionResult> Logout()
    {
        if (HttpContext.CurrentSession() is { } session) await sessions.EndAsync(session.Id, SessionEnd.Cikis);
        await signInManager.SignOutAsync();
        TempData["LogoutMessage"] = "Oturumunuz güvenli bir şekilde kapatıldı.";
        return RedirectToAction(nameof(Login));
    }

    // ------------------------------------------------------------------ Oturumun süresi (session-guard.js)

    /// <summary>Oturumun kalan süresi. Sormak süreyi uzatmaz; başka bir sekmede çalışılıyorsa uyarı gösterilmez.</summary>
    [HttpGet]
    [Authorize]
    [NotActivity]
    [OpenWithTemporaryPassword]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult SessionStatus() => Json(new { left = HttpContext.SecondsLeft() });

    /// <summary>"Oturumu Uzat" düğmesi ve sunucuya istek göndermeden uzun süre çalışılan sayfalar.</summary>
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [OpenWithTemporaryPassword]
    public IActionResult ExtendSession() => Json(new { left = HttpContext.SecondsLeft() });

    // ------------------------------------------------------------------ Şifremi unuttum

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> ForgotPassword() => View(new ForgotPasswordViewModel { IsReady = await mail.IsReadyAsync() });

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
    {
        model.IsReady = await mail.IsReadyAsync();
        if (!ModelState.IsValid || !model.IsReady) return View(model);

        switch (await resets.RequestAsync(model.Account, HttpContext.LocalAddress()))
        {
            case ResetAnswer.Accepted:
                (model.IsSent, model.IsTrial) = (true, mail.PickupFolder is not null);
                if (HttpContext.IsFromThisComputer()) model.PickupFolder = mail.PickupFolder;
                break;
            case ResetAnswer.TooMany:
                Response.StatusCode = StatusCodes.Status429TooManyRequests;
                ModelState.AddModelError(string.Empty, "Kısa sürede çok fazla istek gönderildi. Bir dakikada 1, 15 dakikada 3, bir günde 10 bağlantı istenebilir; biraz bekleyip yeniden deneyin.");
                break;
            case ResetAnswer.MailFailed:
                ModelState.AddModelError(string.Empty, "Mail şu an iletilemedi, lütfen daha sonra tekrar deneyin.");
                break;
            default:
                model.IsReady = false;
                break;
        }
        return View(model);
    }

    /// <summary>E-postadaki bağlantı.</summary>
    [HttpGet]
    [AllowAnonymous]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ResetPassword(string? token)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer"; // bağlantıdaki anahtar başka bir siteye gitmesin
        return View(new ResetPasswordViewModel { Token = await resets.IsValidAsync(token) ? token! : "" });
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
    {
        if (ModelState.IsValid && InternetTunnel.IsDemoPassword(model.NewPassword)) ModelState.AddModelError(nameof(model.NewPassword), InternetTunnel.KnownPasswordMessage);
        if (!ModelState.IsValid) return View(model);

        if (await resets.ResetAsync(model.Token, model.NewPassword) is not { } problems)
        {
            ModelState.Clear();
            return View(new ResetPasswordViewModel()); // bağlantı bu sırada geçersiz oldu
        }
        AddPasswordProblems(nameof(model.NewPassword), problems);
        if (!ModelState.IsValid) return View(model);

        TempData["LogoutMessage"] = "Şifreniz değişti. Yeni şifrenizle giriş yapın.";
        return RedirectToAction(nameof(Login));
    }

    // ------------------------------------------------------------------ Hesabım: kendi bilgileri ve şifresi

    /// <summary>Şifresi geçici olan kullanıcı burada yalnızca şifre bölümünü görür.</summary>
    [HttpGet]
    [Authorize]
    [OpenWithTemporaryPassword]
    public async Task<IActionResult> Index() =>
        await accounts.CurrentAsync(User) is { } user ? await AccountPageAsync(user) : Challenge();

    /// <summary>
    /// Ad soyad, kullanıcı adı ve e-posta. Son ikisiyle giriş yapıldığı için onlar değişirken şimdiki şifre de sorulur.
    /// Rol ve etkinlik buradan değiştirilemez; onları yönetici belirler. Öğrenci yalnızca e-postasını değiştirir: adı ve
    /// numarası öğretim elemanının listesinden gelir.
    /// </summary>
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(ProfileViewModel model)
    {
        if (await accounts.CurrentAsync(User) is not { } user) return Challenge();
        if (user.StudentId is not null)
        {
            (model.FullName, model.UserName) = (user.FullName, user.UserName!); // formda yoktur; gönderilse de dikkate alınmaz
            ModelState.Remove(nameof(model.FullName));
            ModelState.Remove(nameof(model.UserName));
        }
        else if (string.IsNullOrWhiteSpace(model.Email)) ModelState.AddModelError(nameof(model.Email), "E-posta zorunludur.");
        if (!ModelState.IsValid) return await AccountPageAsync(user, model);

        var input = new ProfileInput(model.FullName, model.UserName, model.Email, model.BirthYear);
        if (AccountService.ChangesSignIn(user, input) && !await IsCurrentPasswordAsync(user, model.AccountPassword, nameof(model.AccountPassword)))
            return await AccountPageAsync(user, model);
        if (!Accept(await accounts.UpdateProfileAsync(user, input))) return await AccountPageAsync(user, model);

        await signInManager.RefreshSignInAsync(user); // menüdeki ad hemen yenilenir
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Şifre artık Hesabım sayfasındadır; eski adresi 1.4 sürümlü telefon uygulaması açıyor.</summary>
    [HttpGet]
    [Authorize]
    [OpenWithTemporaryPassword]
    public IActionResult ChangePassword() => RedirectToAction(nameof(Index), null, null, "sifre");

    /// <summary>
    /// Şimdiki şifre yeniden sorulur: açık bırakılmış bir bilgisayarda başkası şifreyi değiştiremesin. Değişince
    /// kullanıcının diğer cihazlardaki oturumları kapanır.
    /// </summary>
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [OpenWithTemporaryPassword]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
    {
        if (await accounts.CurrentAsync(User) is not { } user) return Challenge();
        if (!ModelState.IsValid || !await IsCurrentPasswordAsync(user, model.CurrentPassword, nameof(model.CurrentPassword))) return await AccountPageAsync(user);

        // Telefon uygulamasının elindeki anahtar eski şifreyle verilmiştir: onun oturumu da kapanır, yeni şifreyle girilir.
        var (first, inPhoneApp) = (user.HasFirstPassword, Request.IsPhoneApp());
        AddPasswordProblems(nameof(model.NewPassword), await accountSignIn.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword, inPhoneApp ? null : HttpContext.CurrentSession()?.Id));
        if (!ModelState.IsValid) return await AccountPageAsync(user);
        if (inPhoneApp)
        {
            await signInManager.SignOutAsync();
            return RedirectToAction(nameof(Login)); // uygulama bunu görünce kendi giriş ekranını açar
        }

        await signInManager.RefreshSignInAsync(user); // bu cihazdaki oturum açık kalır
        Flash("Şifreniz değişti. Hesabınızın açık olduğu diğer cihazlarda yeni şifreyle giriş yapmanız gerekir.");
        return first ? RedirectToAction("Index", "Home") : RedirectToAction(nameof(Index));
    }

    /// <summary>Kutunun altında yalnızca ilk uyarı görünür; kullanıcı hepsini bir kerede görsün diye birleştirilir.</summary>
    private void AddPasswordProblems(string field, IReadOnlyCollection<string> problems)
    {
        if (problems.Count > 0) ModelState.AddModelError(field, string.Join(" ", problems));
    }

    /// <summary>Uyarı, şifrenin yazıldığı kutunun altına konur.</summary>
    private async Task<bool> IsCurrentPasswordAsync(ApplicationUser user, string? password, string field)
    {
        if (string.IsNullOrEmpty(password))
        {
            ModelState.AddModelError(field, "Kullanıcı adınız veya e-postanız değişiyor; şimdiki şifrenizi yazın.");
            return false;
        }
        if (await accountSignIn.CurrentPasswordProblemAsync(user, password) is not { } problem) return true;
        ModelState.AddModelError(field, problem);
        return false;
    }

    private async Task<ViewResult> AccountPageAsync(ApplicationUser user, ProfileViewModel? profile = null) =>
        View(nameof(Index), new AccountViewModel
        {
            User = user,
            Institution = await accounts.InstitutionNameAsync(user),
            Profile = profile ?? new ProfileViewModel { FullName = user.FullName, UserName = user.UserName!, Email = user.Email, BirthYear = user.BirthYear }
        });

    /// <summary>Android uygulamasının ilk kurulumu için dosyası; kurulu uygulama kendini API'den günceller.</summary>
    [HttpGet]
    [Authorize]
    public IActionResult AndroidApp([FromServices] AndroidAppPackage package) =>
        package.Find() is { } release ? package.Download(release) : NotFound();

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AccessDenied() => View();

    private ViewResult LoginFailed(LoginViewModel model)
    {
        ModelState.AddModelError(string.Empty, InvalidLoginMessage);
        return View(model);
    }
}

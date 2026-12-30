using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Masaüstü uygulamasının ilk açılışı: hiç kullanıcı yokken yönetici hesabı oluşturur. Kullanıcı varsa, başka bir ortamda
/// veya ağdaki başka bir cihazdan açılmaya çalışılırsa sayfa yokmuş gibi davranır.
/// </summary>
[AllowAnonymous]
public class SetupController(AccountService accounts, AccountSignIn accountSignIn, IWebHostEnvironment env) : Controller
{
    /// <summary>İlk hesap açılmayı bekliyor mu? Giriş sayfası buna göre kurulum sayfasına yönlendirir.</summary>
    public static async Task<bool> IsNeededAsync(HttpContext http, IWebHostEnvironment env, AccountService accounts) =>
        env.IsDesktop() && http.IsFromThisComputer() && !await accounts.AnyAsync();

    [HttpGet]
    public async Task<IActionResult> Index() =>
        await IsNeededAsync(HttpContext, env, accounts) ? View(new SetupViewModel()) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Index(SetupViewModel model)
    {
        if (!await IsNeededAsync(HttpContext, env, accounts)) return NotFound();
        if (!ModelState.IsValid) return View(model);

        var (user, problems) = await accounts.CreateFirstAdminAsync(new ProfileInput(model.FullName, model.UserName, model.Email), model.Password);
        if (user is null)
        {
            foreach (var problem in problems) ModelState.AddModelError(string.Empty, problem);
            return View(model);
        }
        await accountSignIn.OpenWebAsync(user);
        return RedirectToAction("Index", "Home");
    }
}

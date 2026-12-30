using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using OptikSinav.BLL;
using OptikSinav.Helpers;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Şifre yenileme bağlantılarını gönderen e-posta hesabı. Ayar bütün kurumlar için ortaktır; bu yüzden yalnızca programın
/// çalıştığı bilgisayardan açılır, ağdaki veya internetteki bir yönetici için sayfa yoktur.
/// </summary>
[Authorize(Policy = AppPolicies.KullaniciYonetimi)]
public class MailSettingsController(MailService mail, AccountService accounts) : AppController
{
    public static bool IsAvailable(HttpContext http) => http.IsFromThisComputer();

    public override void OnActionExecuting(ActionExecutingContext context)
    {
        if (!IsAvailable(HttpContext)) context.Result = NotFound();
    }

    [HttpGet]
    public async Task<IActionResult> Index() => await mail.SettingsAsync() is { } s
        ? View(new MailSettingsViewModel { Host = s.Host, Port = s.Port, Account = s.Account, SiteAddress = s.SiteAddress, IsSaved = true, PickupFolder = mail.PickupFolder })
        : View(new MailSettingsViewModel { PickupFolder = mail.PickupFolder });

    [HttpPost]
    public async Task<IActionResult> Index(MailSettingsViewModel model)
    {
        if (ModelState.IsValid && Accept(await mail.SaveAsync(new MailInput(model.Host, model.Port, model.Account, model.Password, model.SiteAddress)))) return RedirectToAction(nameof(Index));
        (model.IsSaved, model.PickupFolder) = (await mail.SettingsAsync() is not null, mail.PickupFolder);
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Test()
    {
        if (await accounts.CurrentAsync(User) is not { } me) return Challenge();
        Flash(await mail.TestAsync(me, HttpContext.LocalAddress()));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Remove()
    {
        Flash(await mail.RemoveAsync());
        return RedirectToAction(nameof(Index));
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Helpers;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Yöneticinin kurumu. İlk girişte seçilir (InstitutionRequiredFilter buraya yönlendirir); sonra aynı sayfada adı düzeltilir ve
/// kuruma katılmak isteyen yöneticiler onaylanır.
/// </summary>
[Authorize(Policy = AppPolicies.KullaniciYonetimi)]
public class InstitutionController(AccountService accounts, CourseAccessService access, InstitutionService institutions) : AppController
{
    public async Task<IActionResult> Index()
    {
        if (await accounts.CurrentAsync(User) is not { } me) return Challenge();
        if (me.InstitutionId is { } id) return View(await institutions.OverviewAsync(User, me, id));
        return View("Choose", new InstitutionChoiceViewModel
        {
            Requested = await institutions.RequestedNameAsync(me),
            Registered = await institutions.NamesAsync()
        });
    }

    [HttpPost]
    public async Task<IActionResult> Choose(string? name)
    {
        if (await accounts.CurrentAsync(User) is not { } me) return Challenge();
        if (me.InstitutionId is not null) return RedirectToAction(nameof(Index)); // başka sekmede zaten seçilmiş
        var result = await institutions.ChooseAsync(me, name);
        Flash(result);
        return result.Kind == ResultKind.Success ? RedirectToAction("Index", "Home") : RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> CancelRequest()
    {
        if (await accounts.CurrentAsync(User) is not { } me) return Challenge();
        await institutions.CancelRequestAsync(me);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Decide(string userId, bool approve)
    {
        if (await access.InstitutionIdAsync(User) is not { } id || await institutions.DecideAsync(id, userId, approve) is not { } result) return NotFound();
        Flash(result);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Rename(string? name)
    {
        if (await access.InstitutionIdAsync(User) is not { } id) return NotFound();
        Flash(await institutions.RenameAsync(id, name));
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Yanlış kurum seçildiyse, kurum henüz boşken yeniden seçmek için.</summary>
    [HttpPost]
    public async Task<IActionResult> Leave()
    {
        if (await accounts.CurrentAsync(User) is not { } me) return Challenge();
        Flash(await institutions.LeaveAsync(me));
        return RedirectToAction(nameof(Index));
    }
}

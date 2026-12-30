using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Helpers;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>Sahibi artık dersin öğretim elemanı olmayan sınavların başka bir öğretim elemanına devri. Yalnızca sayılar görünür.</summary>
[Authorize(Policy = AppPolicies.KullaniciYonetimi)]
public class HandoverController(HandoverService handover) : AppController
{
    public async Task<IActionResult> Index() =>
        View(new HandoverViewModel { Items = await handover.WaitingAsync(User), Teachers = await handover.TeachersAsync(User) });

    [HttpPost]
    public async Task<IActionResult> Index(int courseId, string? ownerId, string? teacherId)
    {
        if (string.IsNullOrEmpty(teacherId)) Flash("Sınavların devredileceği öğretim elemanını seçin.", ResultKind.Error);
        else if (await handover.TransferAsync(User, courseId, ownerId, teacherId) is { } result) Flash(result);
        else return NotFound();
        return RedirectToAction(nameof(Index));
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Helpers;

namespace OptikSinav.UI.Controllers;

/// <summary>Kurumun işlem geçmişi (FR-012) — yalnızca Yönetici görüntüler. Kayıtlar salt okunurdur; silme/düzenleme yoktur.</summary>
[Authorize(Policy = AppPolicies.KullaniciYonetimi)]
public class AuditLogsController(AuditService audit) : AppController
{
    public async Task<IActionResult> Index(string? q, int page = 1)
    {
        page = Math.Max(1, page);
        var (logs, hasNext) = await audit.SearchAsync(User, q, page);
        ViewBag.Query = q;
        ViewBag.Page = page;
        ViewBag.HasNext = hasNext;
        return View(logs);
    }
}

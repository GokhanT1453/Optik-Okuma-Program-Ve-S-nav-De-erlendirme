using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Helpers;
using OptikSinav.UI.Models;

namespace OptikSinav.UI.Controllers;

public class HomeController(DashboardService dashboard) : AppController
{
    /// <summary>
    /// Panel: kullanıcının erişebildiği ders/sınav özetleri ve bekleyen işler. Yöneticide önce iş bekleyenler (katılma istekleri,
    /// öğretim elemanı olmayan dersler, devredilecek sınavlar), sonra son işlemler.
    /// </summary>
    public async Task<IActionResult> Index()
    {
        if (User.IsInRole(AppRoles.Ogrenci)) return RedirectToAction("Index", "MyResults"); // öğrencinin paneli kendi sonuçlarıdır
        if (!User.IsInRole(AppRoles.Yonetici)) return View(await dashboard.BuildAsync(User));
        return await dashboard.BuildAdminAsync(User) is { } admin ? View("Admin", admin) : RedirectToAction("Index", "Institution");
    }

    [AllowAnonymous]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() =>
        View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}

using Microsoft.AspNetCore.Mvc;
using OptikSinav.Client;
using OptikSinav.BLL;
using OptikSinav.UI.Hosting;

namespace OptikSinav.UI.Controllers.Api;

/// <summary>Android uygulamasının kendini güncellemesi: dağıtılan sürümün bilgisi ve dosyası. Giriş yapmış herkese açıktır.</summary>
[Route("api/app/android")]
public class AppApiController(AndroidAppPackage package) : ApiControllerBase
{
    /// <summary>Dağıtılan sürüm yoksa 404; uygulama bunu "güncelleme yok" sayar.</summary>
    [HttpGet]
    public ActionResult<AndroidRelease> Release() => package.Find() is { } release ? release : NotFound();

    [HttpGet("apk")]
    public IActionResult Download() => package.Find() is { } release ? package.Download(release) : NotFound();
}

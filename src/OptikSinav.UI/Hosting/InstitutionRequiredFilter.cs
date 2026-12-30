using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using OptikSinav.BLL;
using OptikSinav.Helpers;
using OptikSinav.UI.Controllers;
using OptikSinav.UI.Controllers.Api;

namespace OptikSinav.UI.Hosting;

/// <summary>
/// Kurumunu seçmemiş yöneticiyi, hangi sayfayı açarsa açsın kurum seçimine yönlendirir. Kendi hesabı, çıkış ve telefon
/// uygulamasının API'si açık kalır; API yöneticiye zaten sınav veya kullanıcı bilgisi vermez.
/// </summary>
public class InstitutionRequiredFilter(CourseAccessService access) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var user = context.HttpContext.User;
        if (!user.IsInRole(AppRoles.Yonetici) || context.ActionDescriptor is not ControllerActionDescriptor action) return;
        if (action.ControllerTypeInfo == typeof(InstitutionController) || action.ControllerTypeInfo == typeof(AccountController)
            || action.ControllerTypeInfo.IsSubclassOf(typeof(ApiControllerBase))
            || action.EndpointMetadata.OfType<IAllowAnonymous>().Any()) return;

        if (await access.InstitutionIdAsync(user) is null)
            context.Result = new RedirectToActionResult(nameof(InstitutionController.Index), "Institution", null);
    }
}

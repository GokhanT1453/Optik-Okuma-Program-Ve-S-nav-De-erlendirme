using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.Client;
using OptikSinav.BLL.Workflow;
using OptikSinav.BLL;

namespace OptikSinav.UI.Controllers.Api;

public static class ApiAuth
{
    /// <summary>IdentityConstants.BearerScheme değeri (öznitelikte kullanılabilmesi için sabit). Program.cs'de doğrulanır.</summary>
    public const string Scheme = "Identity.Bearer";
}

/// <summary>
/// Mobil istemci API'sinin tabanı. Kimlik doğrulama çerez değil bearer token iledir; tarayıcı token'ı kendiliğinden
/// göndermediği için CSRF riski yoktur ve anti-forgery doğrulaması bu uç noktalarda devre dışıdır.
/// </summary>
[ApiController]
[IgnoreAntiforgeryToken]
[Authorize(AuthenticationSchemes = ApiAuth.Scheme)]
public abstract class ApiControllerBase : ControllerBase
{
    protected string? CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    protected static OperationResponse Error(string message) => new("Error", message);

    /// <summary>
    /// İş akışı işlemini çalıştırır: başarı/uyarı → 200, doğrulama hatası → 400,
    /// iş akışı kuralı ihlali veya eşzamanlılık çakışması → 409.
    /// </summary>
    protected async Task<IActionResult> ExecuteAsync(Func<Task<OperationResult>> operation, Func<string?>? status = null)
    {
        try
        {
            var r = await operation();
            var body = new OperationResponse(r.Kind.ToString(), r.Message, r.EntityId, status?.Invoke());
            return r.Succeeded ? Ok(body) : BadRequest(body);
        }
        catch (WorkflowException ex)
        {
            return Conflict(Error(ex.Message));
        }
        catch (Exception ex) when (ConcurrentEdit.Is(ex))
        {
            return Conflict(Error("Sınav bu sırada başka bir kullanıcı tarafından güncellendi. Yenileyip tekrar deneyin."));
        }
    }
}

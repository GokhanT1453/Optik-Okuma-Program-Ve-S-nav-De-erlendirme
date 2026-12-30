using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.BLL.Workflow;

namespace OptikSinav.UI.Controllers;

/// <summary>Ortak yardımcılar: işlem sonucu mesajları ve iş akışı hatalarının kullanıcıya gösterilmesi.</summary>
public abstract class AppController : Controller
{
    protected string? CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    protected void Flash(OperationResult result)
    {
        TempData["Message"] = result.Message;
        TempData["MessageKind"] = result.Kind.ToString();
    }

    protected void Flash(string message, ResultKind kind = ResultKind.Success) =>
        Flash(new OperationResult(kind, message));

    /// <summary>
    /// İş akışı işlemini çalıştırır. Kural ihlali (WorkflowException) veya eşzamanlı güncelleme çakışması
    /// kullanıcı dostu hata mesajına dönüştürülür; uygulama çökmez.
    /// </summary>
    protected async Task<OperationResult> RunAsync(Func<Task<OperationResult>> operation) =>
        (await SaveAsync(async () => await operation())).Result!;

    /// <summary>Form kaydı için <see cref="RunAsync"/>.</summary>
    protected async Task<SaveResult> SaveAsync(Func<Task<SaveResult>> operation)
    {
        try
        {
            return await operation();
        }
        catch (WorkflowException ex)
        {
            return OperationResult.Fail(ex.Message);
        }
        catch (Exception ex) when (ConcurrentEdit.Is(ex))
        {
            return OperationResult.Fail("Sınav bu sırada başka bir kullanıcı tarafından güncellendi. Sayfayı yenileyip tekrar deneyin.");
        }
    }

    /// <summary>
    /// Form kaydının sonucunu gösterir: alan hatalarını formdaki yerlerine yazar, kaydedildiyse mesajı bırakır.
    /// </summary>
    /// <returns>Kaydedilmediyse false; form yeniden gösterilir.</returns>
    protected bool Accept(SaveResult saved)
    {
        foreach (var error in saved.Errors) ModelState.AddModelError(error.Field, error.Message);
        if (saved.Result is null) return false;
        Flash(saved.Result);
        return true;
    }
}

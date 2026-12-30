using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using OptikSinav.BLL;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Öğrencinin gördüğü tek bölüm: kendi kesinleşmiş sınav sonuçları ve karnesi. Hangi öğrenci olduğu adresten değil,
/// hesabın bağlı olduğu öğrenci kaydından gelir; başkasının sonucu istenirse 404 döner.
/// </summary>
[Authorize(Policy = AppPolicies.KendiSonuclari)]
public class MyResultsController(StudentResultService results) : AppController
{
    private Student? _student;

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var account = await results.AccountAsync(User);
        if (account is null) context.Result = Challenge();
        else
        {
            _student = account.Student;
            await next();
        }
    }

    public async Task<IActionResult> Index() =>
        View(new MyResultsViewModel { Student = _student, Results = _student is null ? [] : await results.ListAsync(_student.Id) });

    /// <param name="id">Öğrencinin kâğıdının kimliği.</param>
    public async Task<IActionResult> Paper(int id) =>
        _student is not null && await results.ReportAsync(_student.Id, id) is { } report ? View("~/Views/Reports/Student.cshtml", report) : NotFound();
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Helpers;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Dersler (FR-001). Dersi yönetici kendi kurumuna ekler, düzenler ve öğretim elemanına atar. Atanan kullanıcılar yalnızca kendi
/// derslerini görür; öğretim elemanı ders sayfasından kendi sınavlarını, öğrenci listesini ve konularını yönetir.
/// </summary>
[Authorize(Policy = AppPolicies.DersGoruntuleme)]
public class CoursesController(CourseService courses) : AppController
{
    public async Task<IActionResult> Index() => View(await courses.ListAsync(User));

    public async Task<IActionResult> Details(int id) =>
        await courses.OverviewAsync(User, id) is { } overview ? View(overview) : NotFound();

    // ------------------------------------------------------------------ Ders ekleme ve düzenleme (Yönetici)

    [Authorize(Policy = AppPolicies.KullaniciYonetimi)]
    public Task<IActionResult> Create() => FormAsync(new CourseFormViewModel());

    [HttpPost]
    [Authorize(Policy = AppPolicies.KullaniciYonetimi)]
    public async Task<IActionResult> Create(CourseFormViewModel model)
    {
        if (!ModelState.IsValid) return await FormAsync(model);
        var saved = await courses.CreateAsync(User, InputOf(model));
        return Accept(saved) ? RedirectToAction(nameof(Details), new { id = saved.Result!.EntityId }) : await FormAsync(model);
    }

    [Authorize(Policy = AppPolicies.KullaniciYonetimi)]
    public async Task<IActionResult> Edit(int id)
    {
        if (await courses.FindAsync(User, id) is not { } c) return NotFound();
        return await FormAsync(new CourseFormViewModel
        {
            Id = c.Id, Code = c.Code, Name = c.Name, Term = c.Term, Description = c.Description, Department = c.Department?.Name
        });
    }

    [HttpPost]
    [Authorize(Policy = AppPolicies.KullaniciYonetimi)]
    public async Task<IActionResult> Edit(int id, CourseFormViewModel model)
    {
        if (!await courses.ExistsAsync(User, id)) return NotFound();
        model.Id = id;
        if (!ModelState.IsValid) return await FormAsync(model);
        if (await courses.UpdateAsync(User, id, InputOf(model)) is not { } saved) return NotFound();
        return Accept(saved) ? RedirectToAction(nameof(Details), new { id }) : await FormAsync(model);
    }

    [HttpPost]
    [Authorize(Policy = AppPolicies.KullaniciYonetimi)]
    public async Task<IActionResult> Delete(int id)
    {
        if (await courses.DeleteAsync(User, id) is not { } result) return NotFound();
        Flash(result);
        return result.Succeeded ? RedirectToAction(nameof(Index)) : RedirectToAction(nameof(Details), new { id });
    }

    // ------------------------------------------------------------------ Ders ↔ kullanıcı atamaları (Yönetici)

    [HttpPost]
    [Authorize(Policy = AppPolicies.KullaniciYonetimi)]
    public async Task<IActionResult> Assign(int id, string userId) => BackToDetails(id, await courses.AssignAsync(User, id, userId));

    [HttpPost]
    [Authorize(Policy = AppPolicies.KullaniciYonetimi)]
    public async Task<IActionResult> Unassign(int id, int assignmentId) => BackToDetails(id, await courses.UnassignAsync(User, id, assignmentId));

    private IActionResult BackToDetails(int id, OperationResult? result)
    {
        if (result is null) return NotFound();
        Flash(result);
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<IActionResult> FormAsync(CourseFormViewModel model)
    {
        var options = await courses.OptionsAsync(User);
        ViewBag.Institution = options.Institution;
        ViewBag.Departments = options.Departments;
        ViewBag.Teachers = options.Teachers;
        return View("Form", model);
    }

    private static CourseInput InputOf(CourseFormViewModel m) => new(m.Code, m.Name, m.Term, m.Department, m.Description, m.TeacherId);
}

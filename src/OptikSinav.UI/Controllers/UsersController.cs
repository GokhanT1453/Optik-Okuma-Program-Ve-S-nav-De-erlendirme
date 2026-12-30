using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Helpers;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Kullanıcı yönetimi — yalnızca Yönetici, yalnızca kendi kurumunda: hesaplar, roller ve ders atamaları. Açılan hesap
/// yöneticinin kurumuna girer; yeni yönetici hesabı ise kurumunu ilk girişinde kendisi seçer. Dışarıdan kayıt (register)
/// yoktur. Öğrenci hesaplarını dersin öğretim elemanı da öğrenci listesinden açabilir (StudentsController).
/// </summary>
[Authorize(Policy = AppPolicies.KullaniciYonetimi)]
public class UsersController(UserService users, CourseService courses) : AppController
{
    /// <param name="students">Öğrenci hesapları kalabalık olacağı için ayrı listelenir.</param>
    public async Task<IActionResult> Index(bool students = false)
    {
        var (list, studentCount) = await users.ListAsync(User, students);
        ViewBag.Students = students;
        ViewBag.StudentCount = studentCount;
        return View(list);
    }

    public Task<IActionResult> Create() => FormAsync(new UserFormViewModel());

    /// <summary>Açılan hesabın geçici şifresi yalnızca dönen sayfada, bir kez görünür.</summary>
    [HttpPost]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Create(UserFormViewModel model)
    {
        model.OldRole = null; // eski rol yeni hesaba verilemez
        var input = InputOf(model);
        var (saved, password) = ModelState.IsValid ? await users.CreateAsync(User, input) : (SaveResult.Invalid(UserService.Validate(User, input, null)), null);
        return Accept(saved) ? View("Password", new UserPasswordViewModel { Password = password!, IsStudent = model.Role == AppRoles.Ogrenci }) : await FormAsync(model);
    }

    /// <summary>Şifresini unutan kullanıcıya yeni geçici şifre.</summary>
    [HttpPost]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> RenewPassword(string id)
    {
        if (await users.FindAsync(User, id) is not { } details) return NotFound();
        if (await users.RenewPasswordAsync(User, details) is { } password)
            return View("Password", new UserPasswordViewModel { Password = password, IsStudent = details.Role == AppRoles.Ogrenci, IsRenewed = true });
        Flash("Kendi şifrenizi Hesabım sayfasından değiştirin.", ResultKind.Error);
        return RedirectToAction(nameof(Edit), new { id });
    }

    /// <summary>Sonuç sayfasının adresi yeniden açılırsa düzenleme sayfasına dönülür.</summary>
    [HttpGet("Users/RenewPassword/{id}")]
    public IActionResult BackFromPassword(string id) => RedirectToAction(nameof(Edit), new { id });

    public async Task<IActionResult> Edit(string id)
    {
        if (await users.FindAsync(User, id) is not { User: var user } details) return NotFound();
        return await FormAsync(new UserFormViewModel
        {
            Id = user.Id, FullName = user.FullName, UserName = user.UserName!, Email = user.Email, Role = details.Role, OldRole = details.OldRole,
            StudentNumber = user.Student?.StudentNumber, BirthYear = user.BirthYear, IsActive = user.IsActive, CourseIds = details.CourseIds
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(string id, UserFormViewModel model)
    {
        if (await users.FindAsync(User, id) is not { } details) return NotFound();
        (model.Id, model.OldRole) = (id, details.OldRole);
        ModelState.Remove(nameof(model.OldRole));

        var input = InputOf(model);
        var saved = ModelState.IsValid ? await users.UpdateAsync(User, details, input) : SaveResult.Invalid(UserService.Validate(User, input, details));
        return Accept(saved) ? BackToList(model) : await FormAsync(model);
    }

    private RedirectToActionResult BackToList(UserFormViewModel model) => RedirectToAction(nameof(Index), new { students = model.Role == AppRoles.Ogrenci });

    private async Task<IActionResult> FormAsync(UserFormViewModel model)
    {
        ViewBag.Courses = await courses.ListAsync(User);
        return View("Form", model);
    }

    private static UserInput InputOf(UserFormViewModel m) =>
        new(m.FullName, m.UserName, m.Email, m.StudentNumber, m.BirthYear, m.Role, m.CourseIds, m.IsActive);
}

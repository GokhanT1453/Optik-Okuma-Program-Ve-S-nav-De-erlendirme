using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.BLL.Analysis;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Öğretim elemanının dersteki öğrenci listesi: elle veya Excel'den ekleme, düzenleme, öğrencilere giriş hesabı açma. Aynı
/// derse atanan başka öğretim elemanının listesi görünmez.
/// </summary>
[Authorize(Policy = AppPolicies.DersSinavYonetimi)]
public class StudentsController(CourseService courses, StudentListService students) : AppController
{
    /// <param name="id">Dersin kimliği.</param>
    public async Task<IActionResult> Index(int id) => await PageAsync(id, new StudentFormViewModel());

    [HttpPost]
    public async Task<IActionResult> Add(int id, StudentFormViewModel model)
    {
        if (!await courses.ExistsAsync(User, id)) return NotFound();
        var number = StudentListParser.Digits(model.Number);
        var (name, section) = Clean(model);
        if (ModelState.IsValid && StudentListParser.Problem(number, name, section) is { } problem) ModelState.AddModelError(string.Empty, problem + ".");
        if (!ModelState.IsValid) return await PageAsync(id, model);

        var result = await students.AddAsync(id, new StudentList([new StudentLine(1, number, name, section)], []), User);
        if (result.Notes.Count > 0) Flash($"{result.Summary} {result.Notes[0]}.", ResultKind.Warning);
        else if (result.Same > 0) Flash($"{number} numaralı öğrenci zaten listede.", ResultKind.Warning);
        else Flash(result.Added > 0 ? $"{name} listeye eklendi." : $"{number} numaralı öğrenci zaten listedeydi; bilgileri güncellendi.");
        // Arka arkaya öğrenci girerken şube yeniden yazılmasın.
        return Redirect(Url.Action(nameof(Index), new { id, section }) + "#ekle");
    }

    [HttpPost]
    [RequestSizeLimit(ListFileReader.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> Upload(int id, IFormFile? file, string? text)
    {
        if (!await courses.ExistsAsync(User, id)) return NotFound();
        if (file is null && string.IsNullOrWhiteSpace(text))
        {
            Flash("Önce Excel dosyasını seçin.", ResultKind.Error);
            return RedirectToAction(nameof(Index), new { id });
        }
        try
        {
            var list = file is not null ? StudentListService.ReadFile(file.ToUpload()) : StudentListParser.Parse(StudentListParser.SplitText(text));
            if (list is null)
            {
                Flash("Öğrenci numarası ve ad soyad sütunları bulunamadı. Listenin ilk satırına \"Öğrenci No\", \"Ad Soyad\" ve \"Şube\" başlıklarını yazın.", ResultKind.Error);
                return RedirectToAction(nameof(Index), new { id });
            }
            // Alınmayan satırlar tek tek gösterilir; uzun liste yönlendirmeyle taşınamadığı için sayfa doğrudan döner.
            return await PageAsync(id, new StudentFormViewModel(), await students.AddAsync(id, list, User));
        }
        catch (InvalidOperationException ex)
        {
            Flash(ex.Message, ResultKind.Error);
            return RedirectToAction(nameof(Index), new { id });
        }
    }

    /// <summary>Doldurulacak boş liste.</summary>
    public IActionResult Sample() =>
        File(StudentListService.SampleFile(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "ogrenci-listesi.xlsx");

    // ------------------------------------------------------------------ Tek öğrenci (id: listedeki satır)

    public async Task<IActionResult> Edit(int id)
    {
        if (await students.FindAsync(User, id) is not { } row) return NotFound();
        ViewBag.Row = row;
        return View(new StudentFormViewModel { Number = row.Student.StudentNumber, FullName = row.Student.FullName, Section = row.Section });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, StudentFormViewModel model)
    {
        if (await students.FindAsync(User, id) is not { } row) return NotFound();
        var (name, section) = Clean(model);
        ModelState.Remove(nameof(model.Number)); // numara değiştirilemez, formdan gelmez
        if (ModelState.IsValid && StudentListParser.Problem(row.Student.StudentNumber, name, section) is { } problem) ModelState.AddModelError(string.Empty, problem + ".");
        if (!ModelState.IsValid)
        {
            ViewBag.Row = row;
            model.Number = row.Student.StudentNumber;
            return View(model);
        }
        Flash(await students.UpdateAsync(row, name, section, User));
        return RedirectToAction(nameof(Index), new { id = row.CourseId });
    }

    [HttpPost]
    public async Task<IActionResult> Remove(int id)
    {
        if (await students.FindAsync(User, id) is not { } row) return NotFound();
        await students.RemoveAsync(row.CourseId, [row]);
        Flash($"{row.Student.FullName} listeden çıkarıldı.");
        return RedirectToAction(nameof(Index), new { id = row.CourseId });
    }

    /// <summary>Yanlış dosya yüklendiyse listeyi baştan kurmak için.</summary>
    [HttpPost]
    public async Task<IActionResult> Clear(int id)
    {
        if (!await courses.ExistsAsync(User, id)) return NotFound();
        await students.ClearAsync(User, id);
        Flash("Öğrenci listesi boşaltıldı. Sınav sonuçları duruyor.");
        return RedirectToAction(nameof(Index), new { id });
    }

    // ------------------------------------------------------------------ Giriş hesapları

    /// <summary>Şifreler yalnızca bu yanıtta görünür: tarayıcı saklamaz, sayfa yenilenince yeniden gösterilmez.</summary>
    [HttpPost]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> OpenAccounts(int id, int? rowId)
    {
        if (await courses.FindAsync(User, id) is not { } course) return NotFound();
        var (opened, problems) = await students.OpenAccountsAsync(User, id, rowId);
        if (opened.Count > 0) return View("Passwords", new PasswordListViewModel { Course = course, Passwords = opened, Problems = problems });

        Flash(problems.Count > 0 ? $"Hesap açılamadı. {problems[0]}" : "Bu öğrencilerin hesabı zaten var.", problems.Count > 0 ? ResultKind.Error : ResultKind.Warning);
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> RenewPassword(int id)
    {
        if (await students.FindAsync(User, id) is not { } row) return NotFound();
        if (await students.RenewPasswordAsync(row) is { } renewed)
            return View("Passwords", new PasswordListViewModel { Course = row.Course, Passwords = [renewed], Renewed = true });
        Flash("Öğrenci kendi şifresini belirlemiş; unuttuysa yeni şifreyi yalnızca yönetici verebilir (Kullanıcılar → Düzenle).", ResultKind.Error);
        return RedirectToAction(nameof(Index), new { id = row.CourseId });
    }

    // Sonucu doğrudan dönen sayfaların adresi yeniden açılırsa (telefonda "yeniden dene", adres çubuğunda Enter) listeye dönülür.

    [HttpGet("Students/Add/{id:int}")]
    [HttpGet("Students/Upload/{id:int}")]
    [HttpGet("Students/OpenAccounts/{id:int}")]
    public IActionResult Back(int id) => RedirectToAction(nameof(Index), new { id });

    [HttpGet("Students/RenewPassword/{id:int}")]
    public async Task<IActionResult> BackFromPassword(int id) =>
        await students.FindAsync(User, id) is { } row ? RedirectToAction(nameof(Index), new { id = row.CourseId }) : NotFound();

    // ------------------------------------------------------------------ Yardımcılar


    private static (string Name, string? Section) Clean(StudentFormViewModel model) =>
        (ExamNaming.Clean(model.FullName), ExamNaming.Clean(model.Section) is { Length: > 0 } section ? section : null);

    private async Task<IActionResult> PageAsync(int id, StudentFormViewModel form, StudentImport? import = null)
    {
        if (await courses.FindAsync(User, id) is not { } course) return NotFound();
        if (form.Section is null && Request.Query["section"].ToString() is { Length: > 0 and <= CourseStudent.MaxSectionLength } last) form.Section = last;
        return View(nameof(Index), new StudentListViewModel
        {
            Course = course,
            Form = form,
            Import = import,
            Students = await students.ListAsync(User, id)
        });
    }
}

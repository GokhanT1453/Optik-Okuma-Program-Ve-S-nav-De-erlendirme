using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.BLL.Templates;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.Omr;
using OptikSinav.Omr.Templates;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Kayıtlı optik şablonları: başka kurumların / yayınevlerinin optik formlarını sisteme tanıtma.
/// Her öğretim elemanı kendi şablonlarını görür ve düzenler; kurumun sahipsiz kalmış ortak şablonlarını yalnızca kullanabilir
/// veya kopyalayabilir (CourseAccessService.Templates). Okutulmuş bir sınavda kullanılan şablonun alanları kilitlidir.
/// </summary>
[Authorize(Policy = AppPolicies.DersSinavYonetimi)]
public class TemplatesController(TemplateService templates) : AppController
{
    public async Task<IActionResult> Index() => View(await templates.ListAsync(User));

    public IActionResult Create() => View(new TemplateCreateViewModel());

    [HttpPost]
    [RequestSizeLimit(ScanImageStore.MaxUploadBytes + 1024 * 1024)]
    public async Task<IActionResult> Create(TemplateCreateViewModel model, IFormFile? photo)
    {
        if (photo is null || photo.Length == 0) ModelState.AddModelError("photo", "Boş formun fotoğrafını veya taramasını seçin.");
        if (!ModelState.IsValid) return View(model);

        try
        {
            var entity = await templates.CreateAsync(model.Name, model.Description, photo!.ToUpload(), CurrentUserId);
            var definition = TemplateService.Definition(entity);
            Flash(definition.Anchor == AnchorMode.CornerMarks
                ? "Form yüklendi; köşe işaretleri bulundu. Şimdi cevap, numara ve ad alanlarını işaretleyin."
                : "Form yüklendi; kâğıdın kenarları kullanıldı. Görüntü düz ve tam görünüyorsa alanları işaretleyin (yan ise 'Döndür').");
            return RedirectToAction(nameof(Edit), new { id = entity.Id });
        }
        catch (OmrException ex)
        {
            ModelState.AddModelError("photo", ex.Message);
            return View(model);
        }
    }

    public async Task<IActionResult> Edit(int id) =>
        await templates.DetailsAsync(User, id) is { } details ? View(details) : NotFound();

    /// <summary>Düzenleyiciden gelen alanlar (JSON). Yuvarlaklar hesaplanıp güncel şablon döner.</summary>
    [HttpPost]
    public async Task<IActionResult> SaveRegions(int id, [FromBody] List<TemplateRegion>? regions)
    {
        if (await templates.FindOwnAsync(User, id) is not { } entity) return NotFound();
        if (regions is null) return BadRequest(new { error = "Alan verisi okunamadı." });

        var result = await templates.SaveRegionsAsync(entity, regions);
        return Json(new
        {
            ok = result.Succeeded,
            kind = result.Kind.ToString(),
            message = result.Message,
            template = TemplateService.Definition(entity),
            questionCount = entity.QuestionCount,
            optionCount = entity.OptionCount
        });
    }

    /// <summary>Doldurulmuş örnekle deneme: okunan cevaplar ve her yuvarlağın doluluğu döner. Kayıt yapılmaz.</summary>
    [HttpPost]
    [RequestSizeLimit(ScanImageStore.MaxUploadBytes + 1024 * 1024)]
    public async Task<IActionResult> Test(int id, IFormFile? photo)
    {
        if (await templates.FindAsync(User, id) is not { } entity) return NotFound();
        if (!entity.IsReady) return BadRequest(new { error = "Önce en az bir cevap alanı tanımlayıp kaydedin." });

        try
        {
            var r = await templates.TestAsync(entity, photo!.ToUpload());
            return Json(new
            {
                answers = r.Answers,
                answered = r.AnsweredQuestionCount,
                studentNumber = r.StudentNumber,
                booklet = r.Booklet?.ToString(),
                confidence = r.Confidence,
                warnings = r.Warnings,
                nameImage = r.NameImagePng is null ? null : "data:image/png;base64," + Convert.ToBase64String(r.NameImagePng),
                bubbles = r.Bubbles.Select(b => new { x = b.X, y = b.Y, rx = b.Rx, ry = b.Ry, fill = b.Fill })
            });
        }
        catch (OmrException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>Düzleştirilmiş boş form görüntüsü.</summary>
    public async Task<IActionResult> Image(int id)
    {
        if (await templates.FindAsync(User, id) is not { } entity) return NotFound();
        var path = templates.ImageFullPath(entity);
        return System.IO.File.Exists(path) ? PhysicalFile(path, "image/jpeg") : NotFound();
    }

    [HttpPost]
    public Task<IActionResult> Rotate(int id) => ManageAsync(id, templates.RotateAsync);

    [HttpPost]
    public Task<IActionResult> ToggleActive(int id) => ManageAsync(id, templates.ToggleActiveAsync);

    [HttpPost]
    public async Task<IActionResult> Duplicate(int id)
    {
        if (await templates.FindAsync(User, id) is not { } entity) return NotFound();
        var copy = await templates.DuplicateAsync(entity, CurrentUserId);
        Flash("Şablonun kopyası oluşturuldu; bu kopyayı düzenleyebilirsiniz.");
        return RedirectToAction(nameof(Edit), new { id = copy.Id });
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        if (await templates.FindOwnAsync(User, id) is not { } entity) return NotFound();
        var result = await templates.DeleteAsync(entity);
        Flash(result);
        return result.Succeeded ? RedirectToAction(nameof(Index)) : RedirectToAction(nameof(Edit), new { id });
    }

    private async Task<IActionResult> ManageAsync(int id, Func<FormTemplate, Task<OperationResult>> operation)
    {
        if (await templates.FindOwnAsync(User, id) is not { } entity) return NotFound();
        Flash(await operation(entity));
        return RedirectToAction(nameof(Edit), new { id });
    }
}

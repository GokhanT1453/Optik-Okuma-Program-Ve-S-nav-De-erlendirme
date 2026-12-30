using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.BLL.Freeform;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.BLL.Workflow;
using OptikSinav.Omr;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Soru kâğıdını kamerayla kaydetme: sayfa ekleme, bulunan soruları denetleme, doğru şıkları işaretleme (question-paper.js).
/// Düzenleyici her değişikliği kendiliğinden kaydeder; her istek sayfanın son halini döner.
/// </summary>
[Authorize(Policy = AppPolicies.DersSinavYonetimi)]
public class QuestionPaperController(ExamService exams, ExamProcessingService processing, QuestionPaperService papers, QuestionPaperStore store) : AppController
{
    private const long MaxRequest = ScanImageStore.MaxUploadBytes + 1024 * 1024;

    public async Task<IActionResult> Index(int id)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (exam.SheetType == SheetType.WordKagidi) return RedirectToAction("Index", "WordPaper", new { id }); // telefon uygulaması bu adresi açar

        var map = FreeformService.MapOf(exam);
        var editable = ExamWorkflow.CanPerform(exam.Status, ExamAction.TanimiDuzenle);
        var problem = exam.SheetType != SheetType.SerbestKagit ? "Bu sınav serbest sınav kâğıdı kullanmıyor."
            : map is { FromCamera: true } ? null
            : !editable ? "Bu sınavın soru kâğıdı kamerayla kaydedilmemiş."
            : map is not null && await exams.HasKeyAsync(id) ? "Bu sınavın cevap anahtarı PDF'e göre okutulmuş; kamerayla kayda geçilemez." : null;
        if (problem is not null)
        {
            Flash(problem, ResultKind.Warning);
            return RedirectToAction("Details", "Exams", new { id });
        }

        // Onaydan sonra anahtar düzeltilmiş olabilir: salt okunur ekranda güncel anahtar görünür.
        if (!editable && (await processing.LatestKeyAsync(id))?.Answers is { } key && key.Length == map!.QuestionCount)
            for (var i = 0; i < key.Length; i++) map.Questions[i].Answer = key[i];
        return View(new QuestionPaperViewModel { Exam = exam, Editable = editable, ReplacesPdf = map is { FromCamera: false }, State = StateOf(exam, map) });
    }

    [HttpPost]
    [RequestSizeLimit(MaxRequest)]
    public Task<IActionResult> AddPage(int id, IFormFile? photo) => EditAsync(id, async exam =>
        photo is null ? OperationResult.Fail("Fotoğraf seçilmedi.") : await papers.AddPageAsync(exam, await ScanImageStore.ReadUploadAsync(photo.ToUpload())));

    [HttpPost]
    public Task<IActionResult> RemovePage(int id, int page) => EditAsync(id, exam => papers.RemovePageAsync(exam, page));

    [HttpPost]
    public Task<IActionResult> MovePageUp(int id, int page) => EditAsync(id, exam => papers.MovePageUpAsync(exam, page));

    [HttpPost]
    public Task<IActionResult> RotatePage(int id, int page) => EditAsync(id, exam => papers.RotatePageAsync(exam, page));

    /// <summary>Kayıtlı fotoğrafta soruları yeniden arar.</summary>
    [HttpPost]
    public Task<IActionResult> FindAgain(int id, int page) => EditAsync(id, exam => papers.FindAgainAsync(exam, page));

    [HttpPost]
    public Task<IActionResult> Save(int id, [FromBody] PaperEdit? edit) => EditAsync(id, async exam =>
        edit is null ? OperationResult.Fail("Gönderilen bilgi okunamadı. Sayfayı yenileyip yeniden deneyin.") : await papers.SaveAsync(exam, edit));

    /// <summary>Cevap anahtarını onaylar; öğrenci kâğıtları okutulabilir.</summary>
    [HttpPost]
    public async Task<IActionResult> Start(int id)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound();
        var result = await RunAsync(() => papers.StartAsync(exam, CurrentUserId));
        if (!result.Succeeded) return BadRequest(new { error = result.Message });
        Flash(result);
        return Json(new { url = Url.Action("Details", "Exams", new { id }) });
    }

    /// <summary>Dokunulan yerdeki şık harfi (sayfada mm); yeni sorunun ilk şıkkıysa basılı soru numarası da.</summary>
    public async Task<IActionResult> Snap(int id, int page, double x, double y, bool first = false) =>
        await exams.FindAsync(User, id) is { } exam ? Json(papers.Snap(exam, page, x, y, first)) : NotFound();

    /// <summary>Kayıtlı sayfanın görüntüsü. Dosya adı yalnızca sınavın haritasında varsa açılır; içerik hiç değişmez.</summary>
    [ResponseCache(Duration = 86400, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> Image(int id, string file) =>
        await exams.FindAsync(User, id) is { } exam && FreeformService.MapOf(exam)?.CameraPages.Any(p => p.File == file) == true && System.IO.File.Exists(store.PathOf(id, file))
            ? PhysicalFile(Path.GetFullPath(store.PathOf(id, file)), "image/jpeg") : NotFound();

    private async Task<IActionResult> EditAsync(int id, Func<Exam, Task<OperationResult>> operation)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound();
        OperationResult result;
        try
        {
            result = await RunAsync(() => operation(exam));
        }
        catch (OmrException ex)
        {
            result = OperationResult.Fail(ex.Message);
        }
        return result.Succeeded
            ? Json(new { message = result.Message, warning = result.Kind == ResultKind.Warning, state = StateOf(exam, FreeformService.MapOf(exam)) })
            : BadRequest(new { error = result.Message });
    }

    private PaperState StateOf(Exam exam, FreeformMap? map) => map is not { FromCamera: true } ? new([], [], null, null)
        : new([.. map.CameraPages.Select(p => new PaperStatePage(Url.Action(nameof(Image), new { id = exam.Id, file = p.File })!, p.Width, p.Height))],
            [.. map.Questions.Select(q => new EditedQuestion(q.Answer?.ToString(), [.. q.Options.Select(o => new MapArea { Page = o.Page, X = o.X, Y = o.Y, W = o.W, H = o.H })], q.Printed))],
            map.NameArea, map.NumberArea);
}

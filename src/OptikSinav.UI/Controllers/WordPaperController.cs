using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.BLL.WordPapers;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.BLL.Workflow;
using OptikSinav.Omr;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Word'den yapıştırılan sorularla sınav kâğıdı hazırlama (word-paper.js): yapıştırma, doğru şıklar, ön izleme, PDF ve Word.
/// Ekran her değişikliği kendiliğinden kaydeder; her istek kâğıdın son halini döner.
/// </summary>
[Authorize(Policy = AppPolicies.DersSinavYonetimi)]
public class WordPaperController(ExamService exams, ExamProcessingService processing, WordPaperService papers, WordPaperStore store) : AppController
{
    public async Task<IActionResult> Index(int id)
    {
        if (await FindAsync(id) is not { } exam) return NotFound();
        if (exam.SheetType != SheetType.WordKagidi)
        {
            Flash("Bu sınavın kâğıdı Word'den yapıştırılarak hazırlanmıyor.", ResultKind.Warning);
            return RedirectToAction("Details", "Exams", new { id });
        }
        var paper = await papers.FindAsync(id);
        var editable = ExamWorkflow.CanPerform(exam.Status, ExamAction.TanimiDuzenle);
        return View(new WordPaperViewModel
        {
            Exam = exam,
            Editable = editable,
            Blocks = PaperContent.FromJson(paper?.ContentJson),
            State = await StateAsync(exam, paper, editable)
        });
    }

    [HttpPost]
    [RequestSizeLimit(12 * 1024 * 1024)]
    public async Task<IActionResult> Save(int id, [FromBody] WordPaperEdit? edit)
    {
        if (await FindAsync(id) is not { } exam) return NotFound();
        var result = edit is null ? OperationResult.Fail("Gönderilen yazı okunamadı. Sayfayı yenileyip yeniden deneyin.") : await RunAsync(() => papers.SaveAsync(exam, edit));
        return result.Succeeded ? Json(new { state = await StateAsync(exam, await papers.FindAsync(id), editable: true) }) : BadRequest(new { error = result.Message });
    }

    /// <summary>Yapıştırılan yazıdaki bir resim. Yalnızca saklanır; kâğıda, yazı kaydedilince girer.</summary>
    [HttpPost]
    [RequestSizeLimit(ScanImageStore.MaxUploadBytes + 1024 * 1024)]
    public async Task<IActionResult> AddImage(int id, IFormFile? image)
    {
        if (await FindAsync(id) is not { } exam) return NotFound();
        if (image is null) return BadRequest(new { error = "Resim seçilmedi." });
        try
        {
            var (picture, error) = await papers.AddPictureAsync(exam, await ScanImageStore.ReadUploadAsync(image.ToUpload()));
            return picture is null ? BadRequest(new { error }) : Json(new { file = picture.File, width = picture.Width, height = picture.Height });
        }
        catch (OmrException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [ResponseCache(Duration = 86400, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> Image(int id, string file) =>
        await exams.ExistsAsync(User, id) && store.Find(id, file) is { } path
            ? PhysicalFile(Path.GetFullPath(path), path.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg") : NotFound();

    /// <summary>Ön izleme sayfası. Adresteki v, kâğıdın halidir: kâğıt değişince adres de değişir.</summary>
    [ResponseCache(Duration = 3600, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> Page(int id, int page, bool filled, string? v)
    {
        if (await FindAsync(id) is not { SheetType: SheetType.WordKagidi } exam || await papers.FindAsync(id) is not { } paper) return NotFound();
        return papers.PagePng(exam, paper, page, filled) is { } png ? File(png, "image/png") : NotFound();
    }

    public Task<IActionResult> Pdf(int id) => DownloadAsync(id, word: false);

    /// <summary>"Word'e dönüştür": aynı kâğıt, soruları düzenlenebilir .docx olarak.</summary>
    public Task<IActionResult> Word(int id) => DownloadAsync(id, word: true);

    private async Task<IActionResult> DownloadAsync(int id, bool word)
    {
        if (await FindAsync(id) is not { } exam) return NotFound();
        var (file, error) = await papers.BuildAsync(exam, word);
        if (file is null)
        {
            Flash(error!, ResultKind.Error);
            return exam.SheetType == SheetType.WordKagidi ? RedirectToAction(nameof(Index), new { id }) : RedirectToAction("Details", "Exams", new { id });
        }
        var name = $"SinavKagidi_{exam.Course.Code}_{exam.Id}";
        return word ? File(file, WordExporter.ContentType, name + ".docx") : File(file, "application/pdf", name + ".pdf");
    }

    /// <summary>Cevap anahtarını onaylar; öğrenci kâğıtları okutulabilir.</summary>
    [HttpPost]
    public async Task<IActionResult> Start(int id)
    {
        if (await FindAsync(id) is not { } exam) return NotFound();
        var result = await RunAsync(() => papers.StartAsync(exam, CurrentUserId));
        if (!result.Succeeded) return BadRequest(new { error = result.Message });
        Flash(result);
        return Json(new { url = Url.Action("Details", "Exams", new { id }) });
    }

    private Task<Exam?> FindAsync(int id) => exams.FindForUpdateAsync(User, id);

    private async Task<WordPaperState> StateAsync(Exam exam, WordPaper? paper, bool editable)
    {
        if (paper is null) return new WordPaperState(Guid.Empty, [], [], "", true, 2, false, false, [], []);
        var view = papers.View(exam, paper);
        var questions = view.Parsed.Questions;
        // Onaydan sonra anahtar düzeltilmiş olabilir: salt okunur ekranda güncel anahtar görünür.
        var key = editable ? null : (await processing.LatestKeyAsync(exam.Id))?.Answers;
        var answers = key?.Length == questions.Count ? key.Select(c => (char?)c).ToList() : view.Answers;
        var open = answers.Count(a => a is null);

        var notes = view.Parsed.Notes.Select(n => new WordPaperNote(n.Kind == NoteKind.Error, n.Text)).ToList();
        var missing = Enumerable.Range(1, questions.Count).Where(n => questions[n - 1] is var q
            && q.Intro.Concat(q.Body).Select(p => p.Plain).Concat(q.Options.Select(o => o.Text)).Any(t => t.Contains(PaperContent.MissingPicture))).ToList();
        if (missing.Count > 0) notes.Insert(0, new WordPaperNote(true, $"Alınamayan resim var ({string.Join(", ", missing)}. soru). Resmi Word'de tek başına kopyalayın, kutuda “{PaperContent.MissingPicture}” yazısını seçip yapıştırın."));
        if (view.PageCount > WordPaperService.MaxPages) notes.Insert(0, new WordPaperNote(true, WordPaperService.TooLong(view.PageCount)));

        var summary = questions.Count == 0
            ? view.Parsed.HasErrors || PaperContent.FromJson(paper.ContentJson).Any(b => b.Rows is not null || !new RichText(b.Runs ?? []).IsEmpty)
                ? "Soru bulunamadı. Soruların başında 1. 2., şıkların başında A) B) olmalı." : ""
            : $"{questions.Count} soru bulundu. {(open > 0 ? $"{open} sorunun doğru şıkkı seçilmedi." : "Hepsinin doğru şıkkı belli.")} Kâğıt {view.PageCount} sayfa{(view.PageCount > 1 ? "; yalnızca ilk sayfa okutulur." : ".")}";

        var version = $"{view.Parsed.Revision}{paper.Columns}{string.Concat(view.Answers.Select(a => a ?? '-'))}";
        string PageUrl(int page, bool filled) => Url.Action(nameof(Page), new { id = exam.Id, page, filled, v = filled || page > 1 ? QuestionParser.Sign(version, 12) : view.Parsed.Revision + paper.Columns })!;
        var pages = questions.Count == 0 ? [] : Enumerable.Range(1, Math.Min(view.PageCount, WordPaperService.MaxPages)).ToList();
        return new WordPaperState(paper.Version,
            [.. questions.Select((q, i) => new WordPaperQuestion(q.Options.Count, answers[i]?.ToString(), q.Signature))],
            notes, summary, questions.Count == 0 || open > 0, paper.Columns, view.CanPrint, view.IsStale,
            [.. pages.Select(p => PageUrl(p, false))], [.. pages.Select(p => PageUrl(p, p == 1))]);
    }
}

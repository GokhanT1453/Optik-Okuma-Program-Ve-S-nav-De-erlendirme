using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.BLL.Freeform;
using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;
using OptikSinav.Helpers;
using OptikSinav.BLL.Workflow;
using OptikSinav.Omr;
using OptikSinav.UI.Hosting;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Toplu okutma: birçok fotoğraf veya tarayıcı PDF'i bir kerede seçilir, kâğıtlar art arda okunup kaydedilir (bulk-scan.js).
/// Tek tek okutmadan farkı, kâğıdın sonuç gösterilmeden kaydedilmesidir; okunamayan alanı olan kâğıt her zamanki gibi kontrol
/// kuyruğuna düşer ve eksik bilgi aynı ekranda tamamlanabilir.
/// </summary>
[Authorize(Policy = AppPolicies.Okutma)]
public class BulkScanController(
    ExamService exams,
    PaperService papers,
    ExamProcessingService processing,
    PaperReadingService reader,
    QuestionPaperService questionPapers,
    ScanImageStore images,
    BulkScanStore store) : AppController
{
    private const long MaxRequest = BulkScanStore.MaxPdfBytes + 1024 * 1024;
    private const string Closed = "Bu sınavda şu anda kâğıt okutulamıyor. Sınav sayfasından durumunu kontrol edin.";

    public async Task<IActionResult> Index(int id)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (!ExamWorkflow.CanPerform(exam.Status, ExamAction.KagitOkut))
        {
            Flash(exam.Status < ExamStatus.AnahtarOnaylandi
                ? "Öğrenci kâğıtlarını okutmadan önce cevap anahtarı okutulup onaylanmalıdır."
                : "Bu sınavda kâğıt okutma aşaması kapalı.", ResultKind.Error);
            return RedirectToAction("Details", "Exams", new { id });
        }
        store.DeleteExpired();
        // Sayfadan çıkılıp dönüldüyse eksik bilgisi yazılmamış kâğıtlar yeniden listelenir.
        var rows = new List<object>();
        foreach (var paperId in await papers.PendingAsync(id)) rows.Add(await RowAsync(exam, paperId));
        ViewBag.Pending = rows;
        return View(exam);
    }

    /// <summary>Bir dosya (görüntü veya PDF); içindeki sayfalar okunmak üzere sıraya konur.</summary>
    [HttpPost]
    [RequestSizeLimit(MaxRequest)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequest)]
    public async Task<IActionResult> Upload(int id, IFormFile? file)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (!ExamWorkflow.CanPerform(exam.Status, ExamAction.KagitOkut)) return BadRequest(new { error = Closed });
        if (file is null) return BadRequest(new { error = "Dosya seçilmedi." });
        try
        {
            return Json(new { pages = await store.AddAsync(id, file.ToUpload()) });
        }
        catch (OmrException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Çok sayfalı kendi sınav kâğıdı: sayfanın hangi kopyaya ait olduğu. Aynı kopyanın sayfaları birlikte okunur. Kamerayla kaydedilmiş
    /// (karekodsuz) kâğıtta yalnızca sayfa numarası bilinir, tanınmayan sayfada 0 döner; kâğıtlara <see cref="Arrange"/> ayırır.
    /// </summary>
    /// <param name="likely">Beklenen sayfa (0'dan); tanımayı hızlandırır.</param>
    [HttpPost]
    public async Task<IActionResult> Identify(int id, string token, int likely = 0)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (await store.LoadAsync(id, [token]) is not { } files) return BadRequest(new { error = Missing });
        try
        {
            if (FreeformService.MapOf(exam) is { FromCamera: true } map) return Json(new { page = questionPapers.IdentifyPage(exam, map, files[0], likely) });
            var (copyNo, page) = FreeformService.IdentifyPage(exam, files[0]);
            return Json(new { copyNo, page });
        }
        catch (OmrException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>Karekodsuz, çok sayfalı kâğıt: sayfaları seçildikleri sıraya göre kâğıtlara ayırır (<see cref="PageSequence"/>).</summary>
    [HttpPost]
    public async Task<IActionResult> Arrange(int id, List<string> tokens, List<int> pages, bool reversed)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (FreeformService.MapOf(exam) is not { FromCamera: true } map || tokens.Count != pages.Count) return BadRequest(new { error = "Sayfa listesi geçersiz." });
        return Json(new
        {
            papers = PageSequence.Arrange(pages, map.PageCount, reversed).Select(g => new
            {
                tokens = g.Items.Select(i => tokens[i]),
                error = g.Error,
                imageUrl = Url.Action(nameof(Page), new { id, token = tokens[g.Items[0]] })
            }),
            looksReversed = !reversed && PageSequence.LooksReversed(pages, map.PageCount)
        });
    }

    private const string Missing = "Sayfa sunucuda bulunamadı. Dosyayı yeniden seçin; daha önce kaydedilen kâğıtlar ikinci kez kaydedilmez.";

    /// <summary>Bir kâğıdı okur ve kaydeder. Okunamayan kâğıt kaydedilmez; nedeni döner.</summary>
    [HttpPost]
    public async Task<IActionResult> Read(int id, List<string> tokens)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound();
        if (!ExamWorkflow.CanPerform(exam.Status, ExamAction.KagitOkut)) return BadRequest(new { error = Closed });
        if (await store.LoadAsync(id, tokens) is not { } files) return BadRequest(new { error = Missing });

        var hash = BulkScanStore.Hash(files);
        if (await papers.FindBySourceAsync(id, hash) is { } earlier)
        {
            store.Delete(id, tokens);
            return Json(await RowAsync(exam, earlier, skipped: true));
        }

        PaperRead read;
        try
        {
            read = await reader.ReadAsync(exam, files, isKey: false);
        }
        catch (OmrException ex)
        {
            return Failed(ex.Message); // sayfa durur: kullanıcı bakıp elle girebilir
        }

        var paths = images.ResolveRelativePaths(id, string.Join(",", read.ImageIds));
        var result = await RunAsync(() => processing.ScanPaperAsync(exam, read.StudentNumber, read.StudentName, read.Answers, ScanSource.WebGoruntu,
            read.Confidence, CurrentUserId, paths.FirstOrDefault(), paths.Skip(1).ToList(), read.Booklet, hash));
        if (!result.Succeeded) return Failed(result.Message);

        store.Delete(id, tokens);
        return Json(await RowAsync(exam, result.EntityId!.Value, notice: read.Notice));

        JsonResult Failed(string message) => Json(new { status = "failed", message, imageUrl = Url.Action(nameof(Page), new { id, token = tokens[0] }) });
    }

    /// <summary>Kontrole düşen kâğıtta eksik kalan numara, ad veya kitapçık; okunan cevaplara dokunulmaz.</summary>
    [HttpPost]
    public async Task<IActionResult> Fix(int id, int paperId, string? studentNumber, string? studentName, string? booklet)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam || await papers.FindAsync(id, paperId) is not { } paper) return NotFound();

        var result = await RunAsync(() => processing.UpdatePaperAsync(exam, paperId, studentNumber ?? paper.ReadStudentNumber,
            studentName ?? paper.ReadStudentName, paper.RawAnswers, CurrentUserId, Booklets.Parse(booklet, exam.BookletCount) ?? paper.Booklet));
        return result.Succeeded ? Json(await RowAsync(exam, paperId)) : BadRequest(new { error = result.Message });
    }

    /// <summary>Henüz okunmamış veya okunamamış sayfanın kendisi.</summary>
    public async Task<IActionResult> Page(int id, string token)
    {
        if (!await exams.ExistsAsync(User, id) || store.Find(id, token) is not { } path) return NotFound();
        return File(ImageTools.ToJpeg(await System.IO.File.ReadAllBytesAsync(path)), "image/jpeg");
    }


    private async Task<object> RowAsync(Exam exam, int paperId, bool skipped = false, string? notice = null)
    {
        var p = (await papers.FindAsync(exam.Id, paperId))!;
        var imageId = await papers.LatestImageIdAsync(paperId);
        string? Image(ScanImageKind kind) => imageId is null || images.Open(exam.Id, imageId, kind) is null ? null
            : Url.Action("ScanImage", "Exams", new { id = exam.Id, imageId, kind = kind == ScanImageKind.Full ? (ScanImageKind?)null : kind });

        var review = p.Status == PaperStatus.KontrolGerekli && !skipped;
        return new
        {
            status = skipped ? "skipped" : review ? "review" : "ok",
            message = skipped ? "Bu görüntü daha önce okutulmuş; ikinci kez kaydedilmedi." : string.Join(". ", new[] { review ? p.ReviewReason : null, notice }.OfType<string>()) is { Length: > 0 } text ? text : null,
            paperId,
            studentNumber = p.ReadStudentNumber,
            studentName = p.ReadStudentName,
            booklet = p.Booklet?.ToString(),
            result = p.Result is null ? null : $"{p.Result.CorrectCount} D / {p.Result.WrongCount} Y / {p.Result.BlankCount} B",
            score = p.Result?.Score.ToString("0.##"),
            needsNumber = review && !StudentIdentityCheck.IsNumberReadable(p.ReadStudentNumber),
            needsName = review && !StudentIdentityCheck.IsNameReadable(p.ReadStudentName),
            needsBooklet = review && exam.BookletCount > 1 && p.Booklet is null,
            imageUrl = Image(ScanImageKind.Full),
            nameImageUrl = Image(ScanImageKind.Name),
            numberImageUrl = Image(ScanImageKind.Number),
            editUrl = Url.Action("EditPaper", "Exams", new { id = exam.Id, paperId })
        };
    }
}
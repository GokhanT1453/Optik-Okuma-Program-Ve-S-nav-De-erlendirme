using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.BLL.Freeform;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.BLL.Workflow;
using OptikSinav.Omr;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers.Api;

/// <summary>Mobil okutma formu: OMR/OCR sonucu (cihazda okunmuş) + isteğe bağlı orijinal fotoğraf.</summary>
public sealed class ScanUpload
{
    public string Answers { get; set; } = string.Empty;
    public string? StudentNumber { get; set; }
    public string? StudentName { get; set; }
    public double? Confidence { get; set; }
    public IFormFile? Image { get; set; }

    /// <summary>Serbest kâğıtta okuma sırasında kaydedilmiş sayfa görüntüleri (virgülle ayrılmış kimlikler).</summary>
    public string? ImageIds { get; set; }

    /// <summary>Kitapçık türü ("A"). Gönderilmezse optik formda görüntüden okunur, okunamazsa kâğıt kontrol kuyruğuna düşer.</summary>
    public string? Booklet { get; set; }
}

/// <summary>
/// Mobil istemcinin sınav iş akışı uç noktaları.
/// Web arayüzüyle AYNI ExamProcessingService kullanılır; kurallar ve sonuçlar birebir aynıdır.
/// </summary>
[Route("api/exams")]
[Authorize(Policy = AppPolicies.Okutma)]
public class ExamsApiController(
    ExamService exams,
    PaperService papers,
    ExamProcessingService processing,
    ScanImageStore images,
    FreeformService freeform,
    PaperReadingService reader) : ApiControllerBase
{
    /// <param name="drafts">Taslak sınavlar da listelensin (uygulamanın 1.2 ve sonraki sürümleri ister).</param>
    [HttpGet]
    public async Task<IReadOnlyList<ExamSummary>> List([FromQuery] bool drafts = false) =>
        await ToSummariesAsync([.. (await exams.ListAsync(User, withTemplates: true)).Where(e => drafts || e.Status != ExamStatus.Taslak)]);

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ExamDetail>> Get(int id)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound(Error("Sınav bulunamadı."));

        var keys = await processing.LatestKeysAsync(exam);
        var key = keys.MaxBy(k => k.Version);
        var canApprove = User.IsInRole(AppRoles.OgretimElemani);

        var map = FreeformService.MapOf(exam);
        var isFreeform = exam.SheetType == SheetType.SerbestKagit;
        var isWord = exam.SheetType == SheetType.WordKagidi;

        var actions = new List<string>();
        if (canApprove && isWord) actions.Add(ExamActions.QuestionPaper);
        if (canApprove && isFreeform && (map is { FromCamera: true } || map is null && ExamWorkflow.CanPerform(exam.Status, ExamAction.TanimiDuzenle)))
            actions.Add(ExamActions.QuestionPaper);
        if (isFreeform && map is { IsValid: true, FromCamera: false } && ExamWorkflow.CanPerform(exam.Status, ExamAction.TanimiDuzenle))
            actions.Add(ExamActions.ScanBlank);
        if (ExamWorkflow.CanPerform(exam.Status, ExamAction.AnahtarOkut) && !isWord && (!isFreeform || map is { BaselineComplete: true }))
            actions.Add(ExamActions.ScanKey);
        if (canApprove && keys.Count == Booklets.Letters(exam.BookletCount).Count && ExamWorkflow.CanPerform(exam.Status, ExamAction.AnahtarOnayla)) actions.Add(ExamActions.ApproveKey);
        if (ExamWorkflow.CanPerform(exam.Status, ExamAction.KagitOkut)) actions.AddRange([ExamActions.ScanPaper, ExamActions.BulkScan]);
        if (canApprove && ExamWorkflow.CanPerform(exam.Status, ExamAction.AnahtarDuzelt)) actions.Add(ExamActions.CorrectKey);
        if (ExamWorkflow.CanPerform(exam.Status, ExamAction.OkumayiBitir)) actions.Add(ExamActions.FinishReading);

        return new ExamDetail((await ToSummariesAsync([exam]))[0], key?.Answers, key?.IsApproved ?? false, actions,
            PaperCamera.For(exam, "", map?.PageCount ?? 1).ToFrame(),
            exam.BookletCount > 1 ? keys.Select(k => new BookletKey(k.Booklet.ToString(), k.Answers, k.IsApproved)).ToList() : null);
    }

    /// <summary>Cevap anahtarı (ilk okutulan kâğıt). Soru sayısı bu kâğıttan belirlenir.</summary>
    [HttpPost("{id:int}/answer-key")]
    [RequestSizeLimit(ScanImageStore.MaxUploadBytes + 1024 * 1024)]
    public async Task<IActionResult> ScanKey(int id, [FromForm] ScanUpload upload)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound(Error("Sınav bulunamadı."));

        return await ExecuteAsync(async () =>
        {
            ExamWorkflow.Apply(exam.Status, ExamAction.AnahtarOkut); // görüntü kaydetmeden önce durumu doğrula
            var (main, extra, booklet) = await ResolveImagesAsync(exam, upload);
            return await processing.ScanAnswerKeyAsync(exam, upload.Answers, ScanSource.MobilKamera, upload.Confidence, CurrentUserId, main, extra, booklet);
        }, () => exam.Status.ToString());
    }

    [HttpPost("{id:int}/answer-key/approve")]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> ApproveKey(int id)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound(Error("Sınav bulunamadı."));
        return await ExecuteAsync(() => processing.ApproveAnswerKeyAsync(exam, CurrentUserId), () => exam.Status.ToString());
    }

    /// <summary>Öğrenci kâğıdı. Okunamayan kimlik/işaretler kâğıdı kontrol kuyruğuna alır (yanıt Kind = Warning).</summary>
    [HttpPost("{id:int}/papers")]
    [RequestSizeLimit(ScanImageStore.MaxUploadBytes + 1024 * 1024)]
    public async Task<IActionResult> ScanPaper(int id, [FromForm] ScanUpload upload)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound(Error("Sınav bulunamadı."));

        return await ExecuteAsync(async () =>
        {
            ExamWorkflow.Apply(exam.Status, ExamAction.KagitOkut);
            var (main, extra, booklet) = await ResolveImagesAsync(exam, upload);
            return await processing.ScanPaperAsync(exam, upload.StudentNumber, upload.StudentName, upload.Answers,
                ScanSource.MobilKamera, upload.Confidence, CurrentUserId, main, extra, booklet);
        }, () => exam.Status.ToString());
    }

    [HttpPost("{id:int}/finish-reading")]
    public async Task<IActionResult> FinishReading(int id)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound(Error("Sınav bulunamadı."));
        return await ExecuteAsync(() => processing.FinishReadingAsync(exam), () => exam.Status.ToString());
    }

    // ------------------------------------------------------------------ Serbest sınav kâğıdı

    /// <summary>Öğretmen kopyasının boş sayfaları (okuma referansı). Alan adı: images (birden çok dosya).</summary>
    [HttpPost("{id:int}/freeform/blank")]
    [RequestSizeLimit(10 * ScanImageStore.MaxUploadBytes)]
    public async Task<IActionResult> ScanBlank(int id, [FromForm(Name = "images")] List<IFormFile> files)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound(Error("Sınav bulunamadı."));
        try
        {
            return await ExecuteAsync(() => freeform.ScanBlankAsync(exam, files.ToUploads()), () => exam.Status.ToString());
        }
        catch (OmrException ex)
        {
            return BadRequest(Error(ex.Message));
        }
    }

    /// <summary>
    /// Sunucuda okuma (kayıt yapmaz). mode = key | paper. Serbest kâğıtta bir kâğıdın tüm sayfaları,
    /// kayıtlı şablonda tek fotoğraf gönderilir. Eski uygulama sürümleri için "freeform/read" yolu korunur.
    /// </summary>
    [HttpPost("{id:int}/read")]
    [HttpPost("{id:int}/freeform/read")]
    [RequestSizeLimit(10 * ScanImageStore.MaxUploadBytes)]
    public async Task<ActionResult<FreeformReadResponse>> ReadFreeform(int id, [FromQuery] string mode, [FromForm(Name = "images")] List<IFormFile> files)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound(Error("Sınav bulunamadı."));
        if (exam.SheetType == SheetType.OptikForm) return BadRequest(Error("Bu sınav sistemin optik formunu kullanıyor; okuma cihazda yapılır."));

        var isKey = mode == "key";
        if (!ExamWorkflow.CanPerform(exam.Status, isKey ? ExamAction.AnahtarOkut : ExamAction.KagitOkut))
            return Conflict(Error("Sınav bu okutma adımı için uygun durumda değil."));
        if (files.Count == 0) return BadRequest(Error("Görüntü seçilmedi."));

        try
        {
            var r = await reader.ReadAsync(exam, await ScanImageStore.ReadUploadsAsync(files.ToUploads()), isKey);
            // Ad alanı gösterilmemişse görüntü kâğıdın bütün üst kısmıdır: telefon başlığı ad sanıp okumasın diye gönderilmez.
            var name = FreeformService.MapOf(exam) is { FromCamera: true, NameArea: null } ? null : r.NameImagePng;
            return new FreeformReadResponse(r.Answers, r.Confidence, r.Warnings, r.CopyNo ?? 0, r.StudentNumber, r.StudentName,
                r.NameKnown, string.Join(",", r.ImageIds), Convert.ToBase64String(name ?? []), Convert.ToBase64String(r.NumberImagePng ?? []),
                r.Booklet?.ToString());
        }
        catch (OmrException ex)
        {
            return BadRequest(Error(ex.Message));
        }
    }

    /// <summary>
    /// Kayıt için görüntüler: yeni yüklenen fotoğraf (optik form) veya okuma sırasında kaydedilmiş sayfalar (serbest kâğıt, şablon).
    /// Kitapçık türü: kullanıcının seçtiği; uygulama göndermediyse (eski sürüm) yüklenen fotoğraftan okunan.
    /// </summary>
    private async Task<(string? Main, IReadOnlyList<string> Extra, char? Booklet)> ResolveImagesAsync(Exam exam, ScanUpload upload)
    {
        var booklet = Booklets.Parse(upload.Booklet, exam.BookletCount);
        if (upload.Image is not null)
        {
            var stored = await SaveImageAsync(exam, upload.Image);
            return (stored?.RelativePath, [], booklet ?? Booklets.Parse(stored?.Omr?.Booklet?.ToString(), exam.BookletCount));
        }
        var paths = images.ResolveRelativePaths(exam.Id, upload.ImageIds);
        return (paths.FirstOrDefault(), paths.Skip(1).ToList(), booklet);
    }

    private async Task<StoredScan?> SaveImageAsync(Exam exam, IFormFile image)
    {
        try
        {
            return await images.SaveAsync(exam.Id, await ScanImageStore.ReadUploadAsync(image.ToUpload()), exam.OptionCount, exam.BookletCount);
        }
        catch (OmrException)
        {
            return null; // Görüntü bozuksa okuma sonucu yine kaydedilir; görüntü yalnızca kanıt amaçlıdır.
        }
    }

    private async Task<List<ExamSummary>> ToSummariesAsync(List<Exam> list)
    {
        var counts = await papers.CountsAsync([.. list.Select(e => e.Id)]);

        return list.Select(e =>
        {
            counts.TryGetValue(e.Id, out var c);
            var map = FreeformService.MapOf(e);
            // Uygulama Word'den hazırlanan kâğıdı kayıtlı şablon gibi okutur: tek fotoğraf çeker, okumayı sunucu yapar.
            var isWord = e.SheetType == SheetType.WordKagidi;
            var isTemplate = isWord || e.SheetType == SheetType.KayitliSablon;
            return new ExamSummary(e.Id, e.Course.Code, e.Course.Name, e.Title, e.ExamDate, e.Status.ToString(),
                e.Status.GetDisplayName(), e.QuestionCount, e.OptionCount, c?.Total ?? 0, c?.Pending ?? 0,
                (isWord ? SheetType.KayitliSablon : e.SheetType).ToString(), isWord && e.QuestionCount is null ? null : isTemplate ? 1 : map?.PageCount, map?.BaselineComplete ?? false,
                isWord ? "Word'den hazırlanan sınav kâğıdı (yalnızca ilk sayfa)" : isTemplate ? e.FormTemplate?.Name : null, e.BookletCount, map?.FromCamera ?? false);
        }).ToList();
    }
}

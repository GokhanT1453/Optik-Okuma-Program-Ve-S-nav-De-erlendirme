using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using OptikSinav.BLL;
using OptikSinav.BLL.Freeform;
using OptikSinav.BLL.Templates;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.BLL.Workflow;
using OptikSinav.UI.Hosting;
using OptikSinav.UI.ViewModels;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Sınav tanımı ve değerlendirme iş akışı. Sınavı <see cref="ExamService"/>, kâğıtları <see cref="PaperService"/> bulur; her
/// POST aksiyonu iş akışı kuralını ExamProcessingService üzerinden sunucu tarafında doğrular. Arayüzde butonun gizli olması
/// tek güvence değildir.
/// </summary>
[Authorize(Policy = AppPolicies.Okutma)]
public class ExamsController(
    ExamService exams,
    PaperService papers,
    CourseService courses,
    TemplateService templates,
    ExamProcessingService processing,
    ScanImageStore images,
    PaperReadingService reader,
    FreeformService freeform,
    PhoneAppDownloads phoneDownloads) : AppController
{
    public async Task<IActionResult> Index(int? courseId, ExamStatus? status)
    {
        ViewBag.Courses = new SelectList((await courses.ListAsync(User)).OrderBy(c => c.Code, StringComparer.Ordinal), "Id", "Code", courseId);
        ViewBag.Status = status;
        return View(await exams.ListAsync(User, courseId, status));
    }

    public async Task<IActionResult> Details(int id) =>
        await exams.OverviewAsync(User, id) is { } overview ? View(overview) : NotFound();

    // ------------------------------------------------------------------ Sınav tanımı

    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> Create(int? courseId, int? templateId)
    {
        if (templateId is { } selected && await templates.FindAsync(User, selected) is null) templateId = null;
        return await FormAsync(new ExamFormViewModel
        {
            CourseId = courseId ?? (await courses.ListAsync(User) is [var only] ? only.Id : null),
            SheetType = templateId is null ? SheetType.OptikForm : SheetType.KayitliSablon,
            FormTemplateId = templateId
        });
    }

    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> Create(ExamFormViewModel model)
    {
        var input = InputOf(model);
        var saved = ModelState.IsValid ? await SaveAsync(() => exams.CreateAsync(User, input)) : SaveResult.Invalid(await exams.ValidateAsync(User, input));
        if (!AcceptExam(saved)) return await FormAsync(model);
        return RedirectToAction(model.SheetType == SheetType.WordKagidi ? "Index" : nameof(Details),
            model.SheetType == SheetType.WordKagidi ? "WordPaper" : "Exams", new { id = saved.Result!.EntityId });
    }

    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> Edit(int id)
    {
        if (await exams.FindDefinitionAsync(User, id) is not { Exam: var exam } definition) return NotFound();
        if (!ExamWorkflow.CanPerform(exam.Status, ExamAction.TanimiDuzenle))
        {
            Flash("Cevap anahtarı onaylandıktan sonra sınav tanımı değiştirilemez.", ResultKind.Error);
            return RedirectToAction(nameof(Details), new { id });
        }

        return await FormAsync(new ExamFormViewModel
        {
            ExamType = exam.ExamType, Sequence = exam.Sequence, TitleNote = exam.TitleNote, ExamDate = exam.ExamDate,
            OptionCount = exam.OptionCount, TotalPoints = exam.TotalPoints, ScoringMethod = exam.ScoringMethod,
            SheetType = exam.SheetType, BookletCount = exam.BookletCount, FormTemplateId = exam.FormTemplateId
        }, definition);
    }

    /// <summary>Formdaki seçimlerden oluşacak sınav adı (canlı ön izleme). Kayıtta aynı kural yeniden uygulanır.</summary>
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> PreviewTitle(ExamFormViewModel model) =>
        await exams.PreviewTitleAsync(User, InputOf(model)) is { } title ? Content(title, "text/plain; charset=utf-8") : NotFound();

    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> Edit(int id, ExamFormViewModel model)
    {
        if (await exams.FindDefinitionAsync(User, id) is not { } definition) return NotFound();
        var input = InputOf(model);
        var saved = ModelState.IsValid ? await SaveAsync(() => exams.UpdateAsync(User, definition, input))
            : SaveResult.Invalid(await exams.ValidateAsync(User, input, definition));
        return AcceptExam(saved) ? RedirectToAction(nameof(Details), new { id }) : await FormAsync(model, definition);
    }

    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public Task<IActionResult> CompleteDefinition(int id) =>
        ExecuteAsync(id, exam => processing.CompleteDefinitionAsync(exam));

    // ------------------------------------------------------------------ Cevap anahtarı

    /// <param name="booklet">Sınav sayfasındaki "B anahtarını okut" düğmesinden gelen kitapçık türü.</param>
    public async Task<IActionResult> ScanKey(int id, string? booklet)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (!ExamWorkflow.CanPerform(exam.Status, ExamAction.AnahtarOkut))
        {
            Flash(exam.Status == ExamStatus.Taslak
                ? "Önce sınav tanımını tamamlayın."
                : "Cevap anahtarı onaylandı; yeniden okutmak için önce anahtarı yeniden açın.", ResultKind.Error);
            return RedirectToAction(nameof(Details), new { id });
        }
        if (exam.SheetType == SheetType.WordKagidi)
        {
            Flash(ExamProcessingService.WordKeyHint, ResultKind.Warning);
            return User.IsInRole(AppRoles.OgretimElemani) ? RedirectToAction("Index", "WordPaper", new { id }) : RedirectToAction(nameof(Details), new { id });
        }
        if (exam.SheetType == SheetType.SerbestKagit && FreeformService.MapOf(exam) is not { BaselineComplete: true })
        {
            Flash("Önce soru kâğıdını kaydedin (PDF ile çalışıyorsanız öğretmen kopyasının boş sayfalarını okutun).", ResultKind.Error);
            return RedirectToAction(nameof(Details), new { id });
        }

        var keys = await processing.LatestKeysAsync(exam);
        ViewBag.Exam = exam;
        ViewBag.Keys = keys;
        ModelState.Remove(nameof(ScanKeyViewModel.Booklet));
        return View(new ScanKeyViewModel
        {
            ExamId = id,
            Booklet = Booklets.Parse(booklet, exam.BookletCount)?.ToString()
                ?? Booklets.Letters(exam.BookletCount).Except(keys.Select(k => k.Booklet)).Select(b => b.ToString()).FirstOrDefault()
        });
    }

    [HttpPost]
    public async Task<IActionResult> ScanKey(ScanKeyViewModel model)
    {
        if (await exams.FindForUpdateAsync(User, model.ExamId) is not { } exam) return NotFound();

        if (ModelState.IsValid)
        {
            var paths = images.ResolveRelativePaths(exam.Id, model.ImageId);
            var result = await RunAsync(() => processing.ScanAnswerKeyAsync(exam, model.Answers,
                paths.Count == 0 ? ScanSource.ManuelGiris : ScanSource.WebGoruntu, null, CurrentUserId,
                paths.FirstOrDefault(), paths.Skip(1).ToList(), Booklets.Parse(model.Booklet, exam.BookletCount)));
            if (result.Succeeded)
            {
                Flash(result);
                return RedirectToAction(nameof(Details), new { id = exam.Id });
            }
            ModelState.AddModelError(nameof(model.Answers), result.Message);
        }

        ViewBag.Exam = exam;
        ViewBag.Keys = await processing.LatestKeysAsync(exam);
        return View(model);
    }

    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public Task<IActionResult> ApproveKey(int id) =>
        ExecuteAsync(id, exam => processing.ApproveAnswerKeyAsync(exam, CurrentUserId));

    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public Task<IActionResult> ReopenKey(int id) =>
        ExecuteAsync(id, exam => processing.ReopenAnswerKeyAsync(exam));

    /// <summary>Onaylı anahtarı düzeltme ve soru iptali: kâğıtlar okutulmuş olsa da yapılabilir, puanlar yeniden hesaplanır.</summary>
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> CorrectKey(int id)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (ExamWorkflow.CanPerform(exam.Status, ExamAction.AnahtarDuzelt)) return View(await exams.CorrectionFormAsync(exam));

        Flash(exam.Status == ExamStatus.Kesinlesti
            ? "Sonuçlar kesinleştiği için anahtar artık değiştirilemez."
            : "Önce cevap anahtarını okutup onaylayın.", ResultKind.Error);
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>Alan adları: key_A_12 = A kitapçığının 12. sorusunun doğru şıkkı, cancel_A_12 = soru iptal edildi.</summary>
    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public Task<IActionResult> CorrectKey(int id, CancelRule rule) =>
        ExecuteAsync(id, exam =>
        {
            var numbers = Enumerable.Range(1, exam.QuestionCount ?? 0).ToList();
            var corrections = Booklets.Letters(exam.BookletCount).ToDictionary(b => b, b => new KeyCorrection(
                string.Concat(numbers.Select(n => Request.Form[$"key_{b}_{n}"].ToString() is { Length: 1 } option ? option : "?")),
                numbers.Where(n => Request.Form.ContainsKey($"cancel_{b}_{n}")).ToHashSet()));
            return processing.CorrectKeyAsync(exam, corrections, rule, CurrentUserId);
        });

    /// <summary>B, C, D kitapçıklarının soru sırası (isteğe bağlı).</summary>
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> BookletOrder(int id)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (exam.BookletCount < 2 || exam.QuestionCount is not > 0)
        {
            Flash(exam.BookletCount < 2 ? "Bu sınavda kitapçık türü yok." : "Önce cevap anahtarlarını okutun; soru sayısı oradan belirlenir.", ResultKind.Error);
            return RedirectToAction(nameof(Details), new { id });
        }
        var order = Entities.BookletOrder.Of(exam);
        return View(new BookletOrderViewModel
        {
            Exam = exam,
            Texts = Booklets.Letters(exam.BookletCount).Where(b => order.Get(b) is not null).ToDictionary(b => b, b => string.Join(' ', order.Get(b)!))
        });
    }

    [HttpPost, ActionName("BookletOrder")]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> SaveBookletOrder(int id)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound();

        var texts = Booklets.Letters(exam.BookletCount).Skip(1).ToDictionary(b => b, b => (string?)Request.Form[$"order_{b}"].ToString());
        var result = await RunAsync(() => processing.SaveBookletOrderAsync(exam, texts));
        if (result.Succeeded)
        {
            Flash(result);
            return RedirectToAction(nameof(Details), new { id });
        }
        ViewData["Error"] = result.Message; // yazılanlar kaybolmasın
        return View("BookletOrder", new BookletOrderViewModel { Exam = exam, Texts = texts.ToDictionary(t => t.Key, t => t.Value ?? "") });
    }

    // ------------------------------------------------------------------ Öğrenci kâğıtları

    public async Task<IActionResult> ScanPaper(int id)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (!ExamWorkflow.CanPerform(exam.Status, ExamAction.KagitOkut))
        {
            Flash(exam.Status < ExamStatus.AnahtarOnaylandi
                ? "Öğrenci kâğıtlarını okutmadan önce cevap anahtarı okutulup onaylanmalıdır."
                : "Bu sınavda kâğıt okutma aşaması kapalı.", ResultKind.Error);
            return RedirectToAction(nameof(Details), new { id });
        }

        return await ScanPaperViewAsync(exam, new ScanPaperViewModel { ExamId = id });
    }

    [HttpPost]
    public async Task<IActionResult> ScanPaper(ScanPaperViewModel model)
    {
        if (await exams.FindForUpdateAsync(User, model.ExamId) is not { } exam) return NotFound();

        if (ModelState.IsValid)
        {
            var paths = images.ResolveRelativePaths(exam.Id, model.ImageId);
            var result = await RunAsync(() => processing.ScanPaperAsync(exam, model.StudentNumber, model.StudentName,
                model.Answers, paths.Count == 0 ? ScanSource.ManuelGiris : ScanSource.WebGoruntu, null, CurrentUserId,
                paths.FirstOrDefault(), paths.Skip(1).ToList(), Booklets.Parse(model.Booklet, exam.BookletCount)));
            if (result.Succeeded)
            {
                // Seri okutma: sonuç gösterilir, form bir sonraki kâğıt için boşaltılır.
                Flash(result);
                return RedirectToAction(nameof(ScanPaper), new { id = exam.Id });
            }
            ModelState.AddModelError(string.Empty, result.Message);
        }

        return await ScanPaperViewAsync(exam, model);
    }

    private async Task<IActionResult> ScanPaperViewAsync(Exam exam, ScanPaperViewModel model)
    {
        var progress = await papers.ProgressAsync(exam.Id);
        ViewBag.Exam = exam;
        ViewBag.PaperCount = progress.PaperCount;
        ViewBag.PendingCount = progress.PendingCount;
        ViewBag.RecentPapers = progress.Recent;
        return View(nameof(ScanPaper), model);
    }

    public async Task<IActionResult> EditPaper(int id, int paperId)
    {
        if (await exams.FindAsync(User, id) is not { } exam || await papers.FindAsync(id, paperId) is not { } paper) return NotFound();

        return await EditPaperViewAsync(exam, ExamWorkflow.CanPerform(exam.Status, ExamAction.KagitDuzelt), new ScanPaperViewModel
        {
            ExamId = id, PaperId = paperId, StudentNumber = paper.ReadStudentNumber, StudentName = paper.ReadStudentName,
            Answers = paper.RawAnswers, Booklet = paper.Booklet?.ToString(), ReviewReason = paper.ReviewReason
        });
    }

    [HttpPost]
    public async Task<IActionResult> EditPaper(ScanPaperViewModel model, string? returnTo)
    {
        if (model.PaperId is not { } paperId || await exams.FindForUpdateAsync(User, model.ExamId) is not { } exam) return NotFound();

        if (ModelState.IsValid)
        {
            var result = await RunAsync(() => processing.UpdatePaperAsync(exam, paperId,
                model.StudentNumber, model.StudentName, model.Answers, CurrentUserId, Booklets.Parse(model.Booklet, exam.BookletCount)));
            if (result.Succeeded)
            {
                Flash(result);
                return returnTo == "review"
                    ? RedirectToAction(nameof(Review))
                    : RedirectToAction(nameof(Details), new { id = exam.Id });
            }
            ModelState.AddModelError(string.Empty, result.Message);
        }

        return await EditPaperViewAsync(exam, canEdit: true, model);
    }

    private async Task<IActionResult> EditPaperViewAsync(Exam exam, bool canEdit, ScanPaperViewModel model)
    {
        ViewBag.Exam = exam;
        ViewBag.CanEdit = canEdit;
        ViewBag.ImageId = await papers.LatestImageIdAsync(model.PaperId!.Value);
        return View(nameof(EditPaper), model);
    }

    [HttpPost]
    public Task<IActionResult> DeletePaper(int id, int paperId) =>
        ExecuteAsync(id, exam => processing.DeletePaperAsync(exam, paperId));

    /// <summary>Kontrol kuyruğu: OCR ile kimliği okunamayan, belirsiz işaretli veya mükerrer kâğıtlar.</summary>
    public async Task<IActionResult> Review() => View(await papers.ReviewQueueAsync(User));

    // ------------------------------------------------------------------ Görüntüden okuma (OMR)

    /// <summary>
    /// Yüklenen fotoğraf/taramayı sunucuda OMR ile okur ve form alanlarını doldurmak için JSON döner.
    /// Kayıt YAPMAZ: kullanıcı sonucu kontrol edip "Kaydet" ile onaylar. mode = "key" | "paper".
    /// </summary>
    [HttpPost]
    [RequestSizeLimit(FreeformMaxRequest)]
    public async Task<IActionResult> ReadImage(int id, string mode, [FromForm(Name = "images")] List<IFormFile> files)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();

        var isKey = mode == "key";
        if (!ExamWorkflow.CanPerform(exam.Status, isKey ? ExamAction.AnahtarOkut : ExamAction.KagitOkut))
            return BadRequest(new { error = "Sınav bu okutma adımı için uygun durumda değil." });
        if (files.Count == 0) return BadRequest(new { error = "Görüntü seçilmedi." });

        PaperRead read;
        try
        {
            read = await reader.ReadAsync(exam, await ScanImageStore.ReadUploadsAsync(files.ToUploads()), isKey);
        }
        catch (Omr.OmrException ex)
        {
            return BadRequest(new { error = ex.Message });
        }

        var warnings = read.Warnings.ToList();
        // Web'de el yazısı OCR yok: ad kayıttan gelmediyse kullanıcı görüntüye bakıp yazar (karekodlu kâğıdın uyarısı okuyucudan gelir).
        if (!isKey && exam.SheetType == SheetType.SerbestKagit && read.CopyNo is null)
            warnings.Add("Öğrenci numarasını kâğıttaki el yazısına bakarak yazın. Öğrenci sistemde kayıtlıysa adı yazmanız gerekmez.");
        else if (!isKey && !read.NameKnown && exam.SheetType != SheetType.SerbestKagit)
            warnings.Add(read.NameImagePng is null
                ? "Ad-soyad kayıtlı değil ve şablonda ad alanı tanımlı değil: kâğıda bakarak yazın (boş bırakılırsa kontrol kuyruğuna alınır)."
                : "Ad-soyad kayıtlı değil: aşağıdaki görüntüye bakarak yazın (boş bırakılırsa kâğıt kontrol kuyruğuna alınır).");

        string? Crop(byte[]? png, ScanImageKind kind) =>
            png is null ? null : Url.Action(nameof(ScanImage), new { id, imageId = read.ImageIds[0], kind });
        return Json(new
        {
            imageId = string.Join(",", read.ImageIds),
            answers = read.Answers,
            questionCount = read.QuestionCount,
            studentNumber = read.StudentNumber,
            studentName = read.StudentName,
            nameFromRecord = read.NameKnown,
            booklet = read.Booklet?.ToString(),
            copyNo = read.CopyNo,
            confidence = read.Confidence,
            warnings,
            nameImageUrl = Crop(read.NameImagePng, ScanImageKind.Name),
            numberImageUrl = Crop(read.NumberImagePng, ScanImageKind.Number)
        });
    }

    /// <summary>Saklanan tarama görüntüsü. Yalnızca sınavın dersine erişimi olan kullanıcılar görebilir.</summary>
    public async Task<IActionResult> ScanImage(int id, string imageId, ScanImageKind kind = ScanImageKind.Full)
    {
        if (!await exams.ExistsAsync(User, id)) return NotFound();
        var file = images.Open(id, imageId, kind);
        return file is null ? NotFound() : PhysicalFile(file.Value.Path, file.Value.ContentType);
    }

    /// <summary>Bu sınava özel yazdırılabilir optik form (PDF). QR kod sınavı tanıtır.</summary>
    public async Task<IActionResult> Form(int id)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        var ownPaper = exam.SheetType switch
        {
            SheetType.SerbestKagit => "Bu sınav kendi soru kâğıdınızı kullanıyor; optik form yazdırmaya gerek yok.",
            SheetType.WordKagidi => "Bu sınavın optik bölümü sınav kâğıdının üstündedir; ayrı optik form yazdırmaya gerek yok.",
            SheetType.KayitliSablon => "Bu sınav kayıtlı bir optik şablonu kullanıyor; o kurumun kendi optik formlarını kullanın.",
            _ => null
        };
        if (ownPaper is not null)
        {
            Flash(ownPaper, ResultKind.Warning);
            return RedirectToAction(nameof(Details), new { id });
        }

        var pdf = Omr.FormRenderer.RenderPdf(new Omr.FormHeader(exam.Course.Code,
            $"{exam.Title} ({exam.ExamDate:dd.MM.yyyy})", exam.Id, exam.BookletCount), exam.OptionCount);
        return File(pdf, "application/pdf", $"OptikForm_{exam.Course.Code}_{exam.Id}.pdf");
    }

    // ------------------------------------------------------------------ Serbest sınav kâğıdı (senaryo 2)

    private const long FreeformMaxRequest = 10 * ScanImageStore.MaxUploadBytes;

    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    [RequestSizeLimit(FreeformService.MaxPdfBytes + 1024 * 1024)]
    public Task<IActionResult> UploadPdf(int id, IFormFile? pdf) =>
        ExecuteAsync(id, exam => freeform.UploadPdfAsync(exam, pdf.ToUpload()));

    /// <summary>Okumaya hazır PDF: 2 öğretmen kopyası + öğrenci kopyaları (öğrenci listesiyle veya isimsiz).</summary>
    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> StampedPdf(int id, int copies, string? roster)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound();
        try
        {
            var (pdf, name) = await freeform.BuildStampedPdfAsync(exam, copies, roster);
            if (Request.IsPhoneApp())
                return RedirectToAction(nameof(PhoneFile), new { key = phoneDownloads.Keep(pdf, "application/pdf", name, CurrentUserId) });
            return File(pdf, "application/pdf", name);
        }
        catch (InvalidOperationException ex)
        {
            Flash(ex.Message, ResultKind.Error);
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    /// <summary>Uygulama içinden istenen dosya: yalnızca hazırlayan kullanıcıya, birkaç dakika boyunca verilir.</summary>
    public IActionResult PhoneFile(string? key) =>
        phoneDownloads.Find(key, CurrentUserId) is { } file ? File(file.Content, file.ContentType, file.FileName) : NotFound();

    /// <summary>Öğretmen kopyasının boş sayfaları: okuma referansı ("ilk okutulan kâğıt").</summary>
    [HttpPost]
    [RequestSizeLimit(FreeformMaxRequest)]
    public Task<IActionResult> ScanBlank(int id, [FromForm(Name = "images")] List<IFormFile> files) =>
        ExecuteAsync(id, async exam =>
        {
            try
            {
                return await freeform.ScanBlankAsync(exam, files.ToUploads());
            }
            catch (Omr.OmrException ex)
            {
                return OperationResult.Fail(ex.Message);
            }
        });

    // ------------------------------------------------------------------ Okuma sonu / kesinleştirme

    [HttpPost]
    public Task<IActionResult> FinishReading(int id) =>
        ExecuteAsync(id, exam => processing.FinishReadingAsync(exam));

    [HttpPost]
    public Task<IActionResult> BackToReading(int id) =>
        ExecuteAsync(id, exam => processing.BackToReadingAsync(exam));

    [HttpPost]
    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public Task<IActionResult> Finalize(int id) =>
        ExecuteAsync(id, exam => processing.FinalizeAsync(exam, CurrentUserId));

    // ------------------------------------------------------------------ Yardımcılar

    private async Task<IActionResult> ExecuteAsync(int id, Func<Exam, Task<OperationResult>> operation)
    {
        if (await exams.FindForUpdateAsync(User, id) is not { } exam) return NotFound();

        Flash(await RunAsync(() => operation(exam)));
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// Formda girilenler. Kâğıt türünün kullanmadığı alanlar yok sayılır: seçenek sayısı Word'den hazırlanan kâğıtta
    /// sorulardan, kayıtlı şablonda şablondan gelir.
    /// </summary>
    private ExamInput InputOf(ExamFormViewModel m)
    {
        if (m.SheetType is SheetType.WordKagidi or SheetType.KayitliSablon) ModelState.Remove(nameof(m.OptionCount));
        if (m.SheetType != SheetType.KayitliSablon) m.FormTemplateId = null;
        return new ExamInput(m.CourseId, m.ExamType, m.Sequence, m.TitleNote, m.ExamDate ?? DateTime.Today, m.OptionCount,
            m.TotalPoints, m.ScoringMethod, m.SheetType, m.BookletCount, m.FormTemplateId);
    }

    /// <summary><see cref="AppController.Accept"/>; ad formda ayrı bir alan olmadığı için hatası ad kutusunda gösterilir.</summary>
    private bool AcceptExam(SaveResult saved) => Accept(saved with
    {
        Errors = [.. saved.Errors.Select(e => e.Field == nameof(Exam.Title) ? e with { Field = nameof(ExamFormViewModel.CurrentTitle) } : e)]
    });

    /// <param name="current">Düzenlenen sınav; yeni sınavda null.</param>
    private async Task<IActionResult> FormAsync(ExamFormViewModel model, ExamDefinition? current = null)
    {
        if (current is { Exam: var exam })
        {
            (model.Id, model.CourseId, model.CurrentTitle, model.OptionCountLocked) = (exam.Id, exam.CourseId, exam.Title, current.HasKey);
            model.NewTitle = ExamService.TitleOf(InputOf(model), exam.Course);
        }
        ViewBag.Courses = await courses.ListAsync(User); // yalnızca kullanıcıya atanmış dersler
        ViewBag.Templates = new SelectList(await templates.OptionsAsync(User, model.FormTemplateId), "Id", "Text", model.FormTemplateId);
        return View("Form", model);
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Helpers;

namespace OptikSinav.UI.Controllers;

/// <summary>
/// Raporlar (FR-010, FR-011). Rapor izleyici yalnızca kesinleşmiş sınavları görür;
/// diğer roller okuması süren sınavların ön izleme raporunu da görebilir.
/// </summary>
[Authorize(Policy = AppPolicies.RaporGoruntuleme)]
public class ReportsController(ReportService reports, SimilarityService similarity) : AppController
{
    public async Task<IActionResult> Index() => View(await reports.ExamsAsync(User));

    public async Task<IActionResult> Exam(int id) =>
        await reports.FindExamAsync(User, id) is { } exam ? View(await reports.BuildAsync(exam)) : NotFound();

    /// <summary>Öğrenci karnesi: konu bazlı güçlü/zayıf yönler ve soru soru cevaplar.</summary>
    public async Task<IActionResult> Student(int id, int paperId) =>
        await reports.FindExamAsync(User, id) is { } exam && await reports.BuildStudentAsync(exam, paperId) is { } student ? View(student) : NotFound();

    // Kopya kontrolü hassas bir şüphe bilgisidir: rapor izleyici ve kontrol görevlisi göremez, Excel raporuna girmez.

    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> Similarity(int id) =>
        await reports.FindExamAsync(User, id) is { } exam ? View(await similarity.BuildAsync(exam)) : NotFound();

    [Authorize(Policy = AppPolicies.DersSinavYonetimi)]
    public async Task<IActionResult> Compare(int id, int a, int b) =>
        await reports.FindExamAsync(User, id) is { } exam && await similarity.CompareAsync(exam, a, b) is { } comparison ? View(comparison) : NotFound();

    public async Task<IActionResult> Excel(int id)
    {
        if (await reports.FindExamAsync(User, id) is not { } exam) return NotFound();

        var report = await reports.BuildAsync(exam);
        var fileName = $"{exam.Course.Code}_{exam.Title}_{exam.ExamDate:yyyyMMdd}.xlsx"
            .Replace(' ', '_');
        foreach (var c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');

        return File(reports.ToExcel(report),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }
}

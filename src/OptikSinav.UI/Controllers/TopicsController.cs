using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OptikSinav.BLL;
using OptikSinav.Helpers;
using OptikSinav.UI.Hosting;

namespace OptikSinav.UI.Controllers;

/// <summary>Ders konuları ve sınav sorularının konulara gruplanması. Gruplar puanı etkilemez; sınav kesinleşse de düzenlenebilir.</summary>
[Authorize(Policy = AppPolicies.DersSinavYonetimi)]
public class TopicsController(CourseService courses, ExamService exams, TopicService topics) : AppController
{
    // ------------------------------------------------------------------ Dersin konuları

    [HttpPost]
    [RequestSizeLimit(ListFileReader.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> Add(int courseId, string? topicText, IFormFile? topicFile)
    {
        if (!await courses.ExistsAsync(User, courseId)) return NotFound();
        try
        {
            var lines = TopicService.ReadLines(topicText, topicFile.ToUpload());
            if (lines.Count == 0) Flash("Konu bulunamadı. Her satıra bir konu yazın veya konu dosyası seçin.", ResultKind.Error);
            else
            {
                var (_, added) = await topics.AddAsync(courseId, CurrentUserId, lines);
                Flash(added == 0 ? "Bu konular zaten listede." : $"{added} konu eklendi.", added == 0 ? ResultKind.Warning : ResultKind.Success);
            }
        }
        catch (InvalidOperationException ex)
        {
            Flash(ex.Message, ResultKind.Error);
        }
        return BackToCourse(courseId);
    }

    [HttpPost]
    public async Task<IActionResult> Rename(int id, string? name)
    {
        if (await topics.FindAsync(User, id) is not { } topic) return NotFound();
        if (await topics.RenameAsync(User, topic, name) is { } result) Flash(result);
        return BackToCourse(topic.CourseId);
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        if (await topics.FindAsync(User, id) is not { } topic) return NotFound();
        Flash(await topics.DeleteAsync(topic));
        return BackToCourse(topic.CourseId);
    }

    // ------------------------------------------------------------------ Sınavın soru grupları

    public async Task<IActionResult> Exam(int id)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        if (exam.QuestionCount is > 0) return View(await topics.GroupsAsync(User, exam));

        Flash("Soruları gruplamak için önce cevap anahtarını okutun; soru sayısı oradan belirlenir.", ResultKind.Error);
        return RedirectToAction("Details", "Exams", new { id });
    }

    [HttpPost]
    [RequestSizeLimit(ListFileReader.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> Exam(int id, string? assignments, string? topicText, IFormFile? topicFile)
    {
        if (await exams.FindAsync(User, id) is not { } exam) return NotFound();
        try
        {
            var lines = TopicService.ReadLines(topicText, topicFile.ToUpload());
            var result = await topics.SaveGroupsAsync(exam, TopicService.ParseAssignments(assignments), lines);
            Flash(lines.Count == 0 && topicFile is not null
                ? OperationResult.Warn("Dosyada konu bulunamadı. " + result.Message)
                : result);
        }
        catch (InvalidOperationException ex)
        {
            // Dosya okunamasa da ekrandaki seçimler kaybolmaz.
            await topics.SaveGroupsAsync(exam, TopicService.ParseAssignments(assignments), []);
            Flash(ex.Message + " Ekrandaki gruplar kaydedildi.", ResultKind.Error);
        }
        return RedirectToAction(nameof(Exam), new { id });
    }

    private RedirectResult BackToCourse(int courseId) =>
        Redirect(Url.Action("Details", "Courses", new { id = courseId }) + "#konular");
}

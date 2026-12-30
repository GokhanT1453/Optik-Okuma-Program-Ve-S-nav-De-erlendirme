using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;
using OptikSinav.Omr;
using OptikSinav.DAL;
using OptikSinav.BLL.Freeform;
using OptikSinav.BLL.Templates;
using OptikSinav.BLL.WordPapers;

namespace OptikSinav.BLL;

/// <summary>Görüntüden okunmuş bir kâğıt (henüz kaydedilmedi). Üç kâğıt türünde de aynı biçimdedir.</summary>
/// <param name="NameKnown">Ad-soyad öğrenci kaydından veya öğrenci listesinden geldi (el yazısından değil).</param>
/// <param name="Booklet">Okunan kitapçık türü; tek türlü sınavda veya okunamadıysa null.</param>
/// <param name="CopyNo">Serbest sınav kâğıdında QR koddaki kopya numarası.</param>
public sealed record PaperRead(
    string Answers, int QuestionCount, string? StudentNumber, string? StudentName, bool NameKnown, char? Booklet,
    double Confidence, IReadOnlyList<string> Warnings, IReadOnlyList<string> ImageIds,
    byte[]? NameImagePng, byte[]? NumberImagePng, int? CopyNo = null)
{
    /// <summary>Kâğıt sorunsuz kaydedilse de toplu okutmada satırda gösterilmesi gereken uyarı.</summary>
    public string? Notice { get; init; }
}

/// <summary>
/// Kâğıt görüntüsünü sınavın kâğıt türüne göre okur: sistemin optik formu, kayıtlı şablon, serbest sınav kâğıdı veya Word'den
/// hazırlanan sınav kâğıdı.
/// Web'deki tek tek ve toplu okutma ile uygulamanın sunucuda okuttuğu kâğıtlar aynı yoldan geçer.
/// </summary>
public class PaperReadingService(ApplicationDbContext db, ScanImageStore images, FreeformService freeform, TemplateService templates, WordPaperService words)
{
    /// <param name="files">Kâğıdın görüntüleri. Serbest sınav kâğıdında bütün sayfalar, diğerlerinde tek görüntü.</param>
    /// <exception cref="OmrException">Kâğıt okunamadığında; ileti kullanıcıya gösterilir.</exception>
    public async Task<PaperRead> ReadAsync(Exam exam, IReadOnlyList<byte[]> files, bool isKey)
    {
        if (files.Count == 0) throw new OmrException("Görüntü seçilmedi.");
        if (exam.SheetType == SheetType.SerbestKagit)
        {
            var f = await freeform.ReadAsync(exam, files, isKey);
            return new PaperRead(f.Answers, f.Answers.Length, f.StudentNumber, f.StudentName, f.FromRoster, null,
                f.Confidence, f.Warnings, f.ImageIds, f.NameImagePng, f.NumberImagePng, f.CopyNo);
        }

        if (exam.SheetType == SheetType.KayitliSablon)
        {
            var (t, imageId) = await templates.ReadForExamAsync(exam, files[0]);
            return await CompleteAsync(exam, isKey, isKey ? t.KeyAnswers : t.AnswersFor(exam.QuestionCount ?? 0), t.AnsweredQuestionCount,
                t.StudentNumber, t.Booklet, t.Confidence, t.Warnings, imageId, t.NameImagePng, t.NumberImagePng);
        }

        if (exam.SheetType == SheetType.WordKagidi)
        {
            if (isKey) throw new OmrException(ExamProcessingService.WordKeyHint);
            if (files.Count > 1) throw new OmrException("Kâğıdın yalnızca ilk sayfası okutulur; tek görüntü seçin.");
            var jpeg = ImageTools.ToJpeg(files[0], 2400);
            var (w, stale) = await words.ReadAsync(exam, jpeg);
            var savedId = await images.SaveRawAsync(exam.Id, jpeg, w.NameImagePng, w.NumberImagePng);
            return await CompleteAsync(exam, false, w.AnswersFor(exam.QuestionCount ?? 0), w.AnsweredQuestionCount, w.StudentNumber, null,
                w.Confidence, [.. w.Warnings, .. stale], savedId, w.NameImagePng, w.NumberImagePng) with { Notice = stale.FirstOrDefault() };
        }

        var stored = await images.SaveAsync(exam.Id, files[0], exam.OptionCount, exam.BookletCount);
        if (stored.Omr is not { } omr || omr.ExamMismatch(exam.Id) is not null)
        {
            images.Delete(exam.Id, stored.ImageId); // kayda geçmeyecek görüntü saklanmaz
            throw new OmrException(stored.OmrError ?? stored.Omr?.ExamMismatch(exam.Id) ?? "Kâğıt okunamadı.");
        }
        return await CompleteAsync(exam, isKey, isKey ? omr.KeyAnswers : omr.AnswersFor(exam.QuestionCount ?? 0), omr.AnsweredQuestionCount,
            omr.StudentNumber, omr.Booklet, omr.Confidence, omr.Warnings, stored.ImageId, omr.NameImagePng, omr.NumberImagePng);
    }

    private async Task<PaperRead> CompleteAsync(Exam exam, bool isKey, string answers, int answered, string? number, char? mark,
        double confidence, IReadOnlyList<string> sheetWarnings, string imageId, byte[]? nameImage, byte[]? numberImage)
    {
        var warnings = sheetWarnings.Where(w => w != (mark is { } m ? OmrReadResult.DescribeBooklet(m) : null)).ToList();
        string? name = null;
        if (isKey)
        {
            if (answers.Length == 0) throw new OmrException("Kâğıtta işaretli cevap bulunamadı.");
            warnings.RemoveAll(w => w.Contains("numara")); // anahtarda öğrenci numarası beklenmez
            number = null;
        }
        else
        {
            if (answered > exam.QuestionCount)
                warnings.Add($"Kâğıtta {exam.QuestionCount}. sorudan sonra da işaret var; yalnızca ilk {exam.QuestionCount} soru değerlendirilir.");
            // El yazısı sunucuda okunmaz: numara kayıtlıysa ad öğrenci kaydından gelir.
            if (number is not null && StudentIdentityCheck.IsNumberReadable(number))
                name = await db.StudentsOf(exam).Where(s => s.StudentNumber == number).Select(s => s.FullName).FirstOrDefaultAsync();
        }

        var (booklet, problem) = BookletOf(exam, mark);
        if (problem is not null) warnings.Add(problem);
        return new PaperRead(answers, isKey ? answered : exam.QuestionCount ?? answers.Length, number, name, name is not null, booklet,
            confidence, warnings, [imageId], nameImage, numberImage);
    }

    /// <summary>Kâğıttaki işareti sınavın kitapçık türüne çevirir; çevrilemiyorsa nedenini de döner.</summary>
    private static (char? Booklet, string? Problem) BookletOf(Exam exam, char? mark)
    {
        if (exam.BookletCount < 2) return (null, null);
        const string choose = " Türü elle seçin.";
        if (mark is null) return (null, "Şablonda kitapçık türü alanı tanımlı değil." + choose);
        if (OmrReadResult.DescribeBooklet(mark.Value) is { } problem) return (null, problem + choose);
        return Booklets.Letters(exam.BookletCount).Contains(mark.Value)
            ? (mark, null)
            : (null, $"Kâğıtta {mark} kitapçığı işaretli; bu sınavda {Booklets.Range(exam.BookletCount)} var." + choose);
    }
}
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;
using OptikSinav.BLL.Workflow;
using OptikSinav.DAL;
using OptikSinav.BLL.Freeform;
using OptikSinav.BLL.WordPapers;

namespace OptikSinav.BLL;


/// <summary>
/// Sınav değerlendirme iş akışının tüm adımları.
/// Her metot önce <see cref="ExamWorkflow"/> ile durum geçişini doğrular (aykırıysa WorkflowException),
/// ardından veriye bağlı ön koşulları kontrol eder. Okunan her kâğıt hemen ara kayıt olarak saklanır.
/// </summary>
public partial class ExamProcessingService(ApplicationDbContext db, AuditService audit)
{
    // ------------------------------------------------------------------ Sınav tanımı

    public async Task<OperationResult> CompleteDefinitionAsync(Exam exam)
    {
        var next = ExamWorkflow.Apply(exam.Status, ExamAction.TanimiTamamla);
        if (exam.SheetType == SheetType.SerbestKagit && FreeformService.MapOf(exam) is not { IsValid: true })
            return OperationResult.Fail("Önce soru kâğıdını kaydedin: boş kâğıdı kamerayla çekin veya sınav PDF'ini yükleyip soru haritasındaki hataları giderin.");
        if (exam.SheetType == SheetType.KayitliSablon &&
            !await db.FormTemplates.AnyAsync(t => t.Id == exam.FormTemplateId && t.QuestionCount > 0))
            return OperationResult.Fail("Sınav için okumaya hazır bir optik şablonu seçin (Şablonlar sayfasında alanları tanımlanmış olmalı).");
        if (exam.SheetType == SheetType.WordKagidi && await WordKeyAsync(exam) is null)
            return OperationResult.Fail("Önce soruları yapıştırıp doğru şıkları seçin.");

        exam.Status = next;
        audit.Add("SinavTanimiTamamlandi", nameof(Exam), exam.Id);
        await db.SaveChangesAsync();
        return OperationResult.Ok("Sınav tanımı tamamlandı. Şimdi cevap anahtarını okutun.");
    }

    // ------------------------------------------------------------------ Cevap anahtarı

    public async Task<OperationResult> ScanAnswerKeyAsync(Exam exam, string? raw, ScanSource source, double? confidence, string? userId,
        string? imagePath = null, IReadOnlyList<string>? extraImagePaths = null, char? booklet = null)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.AnahtarOkut);
        var multiple = exam.BookletCount > 1;
        if (multiple && (booklet is null || !Booklets.Letters(exam.BookletCount).Contains(booklet.Value)))
            return OperationResult.Fail($"Bu anahtarın hangi kitapçığa ait olduğunu seçin ({Booklets.Range(exam.BookletCount)}).");
        var letter = multiple ? booklet!.Value : Booklets.First;

        var parsed = AnswerSheetParser.Parse(raw, exam.OptionCount);
        if (!parsed.Success) return OperationResult.Fail(parsed.Error!);

        // Serbest kâğıtta soru sayısı soru haritasından gelir; anahtar her soruyu karşılamalı.
        var map = exam.SheetType == SheetType.SerbestKagit ? FreeformService.MapOf(exam) : null;
        if (map is not null && parsed.Marks.Count != map.QuestionCount)
            return OperationResult.Fail($"Cevap anahtarı {map.QuestionCount} soru içermeli ({parsed.Marks.Count} girildi).");

        // Word'den hazırlanan kâğıtta anahtar okutulmaz; soruların yapıştırıldığı ekrandan gelir.
        if (exam.SheetType == SheetType.WordKagidi && parsed.Normalized != await WordKeyAsync(exam)) return OperationResult.Fail(WordKeyHint);

        // Kayıtlı şablonda anahtar, formdaki soru sayısını aşamaz.
        if (exam.SheetType == SheetType.KayitliSablon)
        {
            var formQuestions = await db.FormTemplates.Where(t => t.Id == exam.FormTemplateId).Select(t => t.QuestionCount).FirstOrDefaultAsync();
            if (parsed.Marks.Count > formQuestions)
                return OperationResult.Fail($"Optik formda {formQuestions} soru var; cevap anahtarı {parsed.Marks.Count} soru içeriyor.");
        }

        await using var tx = await db.Database.BeginTransactionAsync();

        var version = (await db.AnswerKeys.Where(k => k.ExamId == exam.Id).MaxAsync(k => (int?)k.Version) ?? 0) + 1;
        var key = new AnswerKey { ExamId = exam.Id, Booklet = letter, Version = version, Answers = parsed.Normalized, CreatedById = userId };
        db.AnswerKeys.Add(key);

        // Cevap anahtarı standart hazırlanmamış olabilir: soru sayısı ilk okutulan kâğıttan (anahtar) belirlenir.
        exam.QuestionCount = parsed.Marks.Count;
        if (map is { FromCamera: true }) // kâğıttan okutulan anahtar, soru kâğıdı ekranında da görünsün
        {
            for (var i = 0; i < map.QuestionCount; i++) map.Questions[i].Answer = key.Answers[i] is >= 'A' and <= 'E' and var correct ? correct : null;
            exam.FreeformMapJson = map.ToJson();
        }
        await db.SaveChangesAsync();

        AddExtraPages(exam.Id, null, key.Id, ScanKind.CevapAnahtari, source, extraImagePaths, userId);
        db.ScanRecords.Add(new ScanRecord
        {
            ExamId = exam.Id, AnswerKeyId = key.Id, Kind = ScanKind.CevapAnahtari, Source = source,
            RawData = raw!.Trim(), Confidence = confidence, ImagePath = imagePath, CreatedById = userId
        });
        audit.Add("CevapAnahtariOkutuldu", nameof(AnswerKey), key.Id,
            $"{(multiple ? $"{letter} kitapçığı, " : "")}Sürüm {version}, {parsed.Marks.Count} soru: {key.Answers}");
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        var name = multiple ? $"{letter} kitapçığının cevap anahtarı" : "Cevap anahtarı";
        if (DescribeKeyProblems(parsed) is { } problems)
            return OperationResult.Warn($"{name} kaydedildi ancak bu haliyle onaylanamaz: {problems}. Düzeltip yeniden okutun.", key.Id);

        var read = $"{name} okundu ({parsed.Marks.Count} soru, sürüm {version}).";
        if (!multiple) return OperationResult.Ok($"{read} Kontrol edip onaylayın.", key.Id);

        var keys = await LatestKeysAsync(exam);
        if (keys.Any(k => k.Answers.Length != parsed.Marks.Count))
            return OperationResult.Warn($"{read} Kitapçıkların soru sayısı farklı ({string.Join(", ", keys.Select(k => $"{k.Booklet}: {k.Answers.Length}"))}); onaydan önce eşit olmalı.", key.Id);
        var missing = Booklets.Letters(exam.BookletCount).Except(keys.Select(k => k.Booklet)).ToList();
        return OperationResult.Ok(missing.Count > 0
            ? $"{read} Sırada {string.Join(", ", missing)} kitapçığı var."
            : $"{read} Bütün kitapçıkların anahtarı hazır; kontrol edip onaylayın.", key.Id);
    }

    public async Task<OperationResult> ApproveAnswerKeyAsync(Exam exam, string? userId)
    {
        var next = ExamWorkflow.Apply(exam.Status, ExamAction.AnahtarOnayla);

        var keys = await LatestKeysAsync(exam);
        if (keys.Count == 0) return OperationResult.Fail("Onaylanacak cevap anahtarı yok. Önce anahtarı okutun.");
        var missing = Booklets.Letters(exam.BookletCount).Except(keys.Select(k => k.Booklet)).ToList();
        if (missing.Count > 0) return OperationResult.Fail($"{string.Join(", ", missing)} kitapçığının cevap anahtarı okutulmadı. Önce onu okutun.");

        foreach (var key in keys)
            if (DescribeKeyProblems(AnswerSheetParser.Parse(key.Answers, exam.OptionCount)) is { } problems)
                return OperationResult.Fail($"{(exam.BookletCount > 1 ? $"{key.Booklet} kitapçığının cevap" : "Cevap")} anahtarı onaylanamaz: {problems}.");

        if (exam.SheetType == SheetType.SerbestKagit)
        {
            var map = FreeformService.MapOf(exam);
            if (map is not { IsValid: true }) return OperationResult.Fail("Soru kâğıdı kayıtlı değil. Önce soru kâğıdını kaydedin.");
            // Anahtar okutulduktan sonra soru kâğıdı ekranında soru veya cevap değişmiş olabilir; eski anahtar onaylanmasın.
            if (map.FromCamera && keys[0].Answers != string.Concat(map.Questions.Select(q => q.Answer ?? '?')))
                return OperationResult.Fail("Soru kâğıdında işaretli cevaplar bu anahtarla aynı değil. Anahtarı soru kâğıdı ekranından onaylayın.");
        }

        // Anahtar kaydedildikten sonra sorular veya doğru şıklar değişmiş olabilir; eski anahtar onaylanmasın.
        if (exam.SheetType == SheetType.WordKagidi && keys[0].Answers != await WordKeyAsync(exam))
            return OperationResult.Fail("Sorularda seçili doğru şıklar bu anahtarla aynı değil. Anahtarı, soruların yapıştırıldığı ekrandan onaylayın.");

        var count = keys[0].Answers.Length;
        if (keys.Any(k => k.Answers.Length != count))
            return OperationResult.Fail($"Kitapçıkların soru sayısı aynı olmalı ({string.Join(", ", keys.Select(k => $"{k.Booklet}: {k.Answers.Length}"))}).");

        await using var tx = await db.Database.BeginTransactionAsync();

        // Sorular onaylanan anahtardan yeniden üretilir; toplam puan sorulara eşit dağıtılır. Daha önce iptal edilmiş sorular iptal kalır.
        var cancelled = (await db.ExamQuestions.Where(q => q.ExamId == exam.Id && q.IsCancelled && q.Number <= count)
            .Select(q => new { q.Booklet, q.Number }).ToListAsync()).ToLookup(q => q.Booklet, q => q.Number);
        await db.ExamQuestions.Where(q => q.ExamId == exam.Id).ExecuteDeleteAsync();
        foreach (var key in keys)
        {
            var voided = cancelled[key.Booklet].ToHashSet();
            if (voided.Count == count) voided.Clear();
            var points = PointsOf(exam.TotalPoints, count, voided, exam.CancelRule);
            for (var i = 0; i < count; i++)
            {
                db.ExamQuestions.Add(new ExamQuestion
                {
                    ExamId = exam.Id, Booklet = key.Booklet, Number = i + 1, CorrectOption = key.Answers[i], Points = points[i],
                    IsCancelled = voided.Contains(i + 1)
                });
            }

            key.IsApproved = true;
            key.ApprovedAt = DateTime.UtcNow;
            key.ApprovedById = userId;
            audit.Add("CevapAnahtariOnaylandi", nameof(AnswerKey), key.Id, $"{(exam.BookletCount > 1 ? $"{key.Booklet} kitapçığı, " : "")}Sürüm {key.Version}");
        }
        exam.QuestionCount = count;
        exam.Status = next;

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        var kept = cancelled[Booklets.First].Count();
        return OperationResult.Ok((exam.BookletCount > 1 ? "Cevap anahtarları onaylandı." : "Cevap anahtarı onaylandı.")
            + (kept > 0 ? $" Daha önce iptal edilen {kept} soru iptal kaldı." : "")
            + " Öğrenci kâğıtlarını okutmaya başlayabilirsiniz.");
    }

    public async Task<OperationResult> ReopenAnswerKeyAsync(Exam exam)
    {
        var next = ExamWorkflow.Apply(exam.Status, ExamAction.AnahtariYenidenAc);
        if (await db.StudentExamPapers.AnyAsync(p => p.ExamId == exam.Id))
            return OperationResult.Fail("Öğrenci kâğıdı okutulmuş bir sınavın anahtarı yeniden açılamaz.");

        foreach (var key in await db.AnswerKeys.Where(k => k.ExamId == exam.Id && k.IsApproved).ToListAsync()) key.IsApproved = false;
        exam.Status = next;

        audit.Add("CevapAnahtariYenidenAcildi", nameof(Exam), exam.Id);
        await db.SaveChangesAsync();
        return OperationResult.Ok(exam.SheetType == SheetType.WordKagidi
            ? "Cevap anahtarı yeniden açıldı. Soruları ve doğru şıkları düzeltip yeniden onaylayın."
            : "Cevap anahtarı yeniden açıldı. Yeni anahtar okutup tekrar onaylayın.");
    }

    public const string WordKeyHint = "Bu sınavda cevap anahtarı okutulmaz; doğru şıklar soruların yapıştırıldığı ekranda seçilir.";

    private async Task<string?> WordKeyAsync(Exam exam) => WordPaperService.KeyOf(await db.WordPapers.AsNoTracking().FirstOrDefaultAsync(p => p.ExamId == exam.Id));

    // ------------------------------------------------------------------ Öğrenci kâğıtları

    public async Task<OperationResult> ScanPaperAsync(Exam exam, string? studentNumber, string? studentName, string? raw,
        ScanSource source, double? confidence, string? userId, string? imagePath = null, IReadOnlyList<string>? extraImagePaths = null,
        char? booklet = null, string? sourceHash = null)
    {
        var next = ExamWorkflow.Apply(exam.Status, ExamAction.KagitOkut);

        var parsed = AnswerSheetParser.Parse(raw, exam.OptionCount);
        if (!parsed.Success) return OperationResult.Fail(parsed.Error!);
        if (parsed.Marks.Count != exam.QuestionCount)
            return OperationResult.Fail($"Okunan cevap sayısı ({parsed.Marks.Count}) cevap anahtarındaki soru sayısıyla ({exam.QuestionCount}) eşleşmiyor. Kâğıdı yeniden okutun.");

        await using var tx = await db.Database.BeginTransactionAsync();

        var paper = new StudentExamPaper
        {
            ExamId = exam.Id,
            ReadStudentNumber = CleanNumber(studentNumber),
            ReadStudentName = CleanName(studentName),
            Booklet = BookletOf(exam, booklet),
            RawAnswers = parsed.Normalized,
            SourceHash = sourceHash,
            ScannedById = userId
        };
        db.StudentExamPapers.Add(paper);
        await EvaluatePaperAsync(exam, paper, parsed, reviewed: false);
        exam.Status = next;
        await db.SaveChangesAsync();

        // Ek sayfalar önce eklenir; kimlik kırpıntılı 1. sayfa en son kayıt olur (kontrol ekranı onu gösterir).
        AddExtraPages(exam.Id, paper.Id, null, ScanKind.OgrenciKagidi, source, extraImagePaths, userId);
        db.ScanRecords.Add(new ScanRecord
        {
            ExamId = exam.Id, PaperId = paper.Id, Kind = ScanKind.OgrenciKagidi, Source = source,
            RawData = $"{studentNumber} | {studentName} | {raw?.Trim()}", Confidence = confidence, ImagePath = imagePath,
            CreatedById = userId
        });
        audit.Add("OgrenciKagidiOkutuldu", nameof(StudentExamPaper), paper.Id,
            $"{paper.ReadStudentNumber} {paper.ReadStudentName} → {paper.Status.GetDisplayName()}");
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return paper.Status == PaperStatus.KontrolGerekli
            ? OperationResult.Warn($"Kâğıt kaydedildi ancak kontrol gerekiyor: {paper.ReviewReason}. Kâğıt kontrol kuyruğuna alındı.", paper.Id)
            : OperationResult.Ok($"{paper.ReadStudentNumber} - {paper.ReadStudentName}{(paper.Booklet is { } b ? $" ({b} kitapçığı)" : "")}: {paper.Result!.CorrectCount} D / {paper.Result.WrongCount} Y / {paper.Result.BlankCount} B, puan {paper.Result.Score:0.##}", paper.Id);
    }

    /// <summary>Kontrol kuyruğundaki (veya hatalı okunan) kâğıdın kullanıcı tarafından düzeltilmesi.</summary>
    public async Task<OperationResult> UpdatePaperAsync(Exam exam, int paperId, string? studentNumber, string? studentName,
        string? raw, string? userId, char? booklet = null)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.KagitDuzelt);

        var paper = await db.StudentExamPapers.FirstOrDefaultAsync(p => p.Id == paperId && p.ExamId == exam.Id);
        if (paper is null) return OperationResult.Fail("Kâğıt bulunamadı.");

        var parsed = AnswerSheetParser.Parse(raw, exam.OptionCount);
        if (!parsed.Success) return OperationResult.Fail(parsed.Error!);
        if (parsed.Marks.Count != exam.QuestionCount)
            return OperationResult.Fail($"Cevap sayısı ({parsed.Marks.Count}) soru sayısıyla ({exam.QuestionCount}) eşleşmiyor.");

        await using var tx = await db.Database.BeginTransactionAsync();

        static string Describe(StudentExamPaper p) =>
            $"{p.ReadStudentNumber} | {p.ReadStudentName} | {(p.Booklet is { } b ? $"{b} kitapçığı | " : "")}{p.RawAnswers}";
        var before = Describe(paper);

        // Eski soru cevapları ve sonuç silinip yeniden hesaplanır.
        await db.StudentAnswers.Where(a => a.PaperId == paper.Id).ExecuteDeleteAsync();
        await db.ExamResults.Where(r => r.PaperId == paper.Id).ExecuteDeleteAsync();

        paper.ReadStudentNumber = CleanNumber(studentNumber);
        paper.ReadStudentName = CleanName(studentName);
        paper.Booklet = BookletOf(exam, booklet);
        paper.RawAnswers = parsed.Normalized;
        paper.ReviewedAt = DateTime.UtcNow;
        paper.ReviewedById = userId;
        await EvaluatePaperAsync(exam, paper, parsed, reviewed: true);

        db.ScanRecords.Add(new ScanRecord
        {
            ExamId = exam.Id, PaperId = paper.Id, Kind = ScanKind.OgrenciKagidi, Source = ScanSource.Duzeltme,
            RawData = Describe(paper), CreatedById = userId
        });
        audit.Add("OgrenciKagidiDuzeltildi", nameof(StudentExamPaper), paper.Id, $"Önce: {before} → Sonra: {Describe(paper)}");
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return paper.Status == PaperStatus.KontrolGerekli
            ? OperationResult.Warn($"Değişiklikler kaydedildi ancak kontrol hâlâ gerekiyor: {paper.ReviewReason}", paper.Id)
            : OperationResult.Ok("Kâğıt düzeltildi ve puanlandı.", paper.Id);
    }

    public async Task<OperationResult> DeletePaperAsync(Exam exam, int paperId)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.KagitDuzelt);

        var paper = await db.StudentExamPapers.FirstOrDefaultAsync(p => p.Id == paperId && p.ExamId == exam.Id);
        if (paper is null) return OperationResult.Fail("Kâğıt bulunamadı.");

        db.StudentExamPapers.Remove(paper);
        audit.Add("OgrenciKagidiSilindi", nameof(StudentExamPaper), paper.Id,
            $"{paper.ReadStudentNumber} | {paper.ReadStudentName} | {paper.RawAnswers}");
        await db.SaveChangesAsync();
        return OperationResult.Ok("Kâğıt silindi.");
    }

    // ------------------------------------------------------------------ Okuma sonu ve kesinleştirme

    public async Task<OperationResult> FinishReadingAsync(Exam exam)
    {
        var next = ExamWorkflow.Apply(exam.Status, ExamAction.OkumayiBitir);
        if (!await db.StudentExamPapers.AnyAsync(p => p.ExamId == exam.Id))
            return OperationResult.Fail("Henüz hiç öğrenci kâğıdı okutulmadı.");

        exam.Status = next;
        audit.Add("OkumaBitirildi", nameof(Exam), exam.Id);
        await db.SaveChangesAsync();

        var pending = await PendingReviewCountAsync(exam.Id);
        return pending > 0
            ? OperationResult.Warn($"Okuma bitirildi. Kesinleştirmeden önce kontrol kuyruğundaki {pending} kâğıdı düzeltin.")
            : OperationResult.Ok("Okuma bitirildi. Sonuçları kontrol edip kesinleştirebilirsiniz.");
    }

    public async Task<OperationResult> BackToReadingAsync(Exam exam)
    {
        exam.Status = ExamWorkflow.Apply(exam.Status, ExamAction.OkumayaDon);
        audit.Add("OkumayaGeriDonuldu", nameof(Exam), exam.Id);
        await db.SaveChangesAsync();
        return OperationResult.Ok("Okuma aşamasına geri dönüldü; yeni kâğıt okutabilirsiniz.");
    }

    public async Task<OperationResult> FinalizeAsync(Exam exam, string? userId)
    {
        var next = ExamWorkflow.Apply(exam.Status, ExamAction.Kesinlestir);

        var pending = await PendingReviewCountAsync(exam.Id);
        if (pending > 0)
            return OperationResult.Fail($"Kontrol kuyruğunda {pending} kâğıt var. Tüm kâğıtlar düzeltilmeden sonuçlar kesinleştirilemez.");

        var results = await db.ExamResults.Where(r => r.ExamId == exam.Id).ToListAsync();
        if (results.Count == 0) return OperationResult.Fail("Kesinleştirilecek sonuç yok.");

        foreach (var r in results) r.IsFinal = true;
        exam.Status = next;
        exam.FinalizedAt = DateTime.UtcNow;
        exam.FinalizedById = userId;

        audit.Add("SonuclarKesinlestirildi", nameof(Exam), exam.Id, $"{results.Count} öğrenci");
        await db.SaveChangesAsync();
        return OperationResult.Ok($"{results.Count} öğrencinin sonucu kesinleştirildi. Raporlar hazır.");
    }

    public Task<int> PendingReviewCountAsync(int examId) =>
        db.StudentExamPapers.CountAsync(p => p.ExamId == examId && p.Status == PaperStatus.KontrolGerekli);

    public Task<AnswerKey?> LatestKeyAsync(int examId) =>
        db.AnswerKeys.Where(k => k.ExamId == examId).OrderByDescending(k => k.Version).FirstOrDefaultAsync();

    /// <summary>Her kitapçığın en son anahtarı, kitapçık sırasıyla. Tek türlü sınavda en çok bir kayıt döner.</summary>
    public async Task<IReadOnlyList<AnswerKey>> LatestKeysAsync(Exam exam)
    {
        var letters = Booklets.Letters(exam.BookletCount);
        var keys = await db.AnswerKeys.Where(k => k.ExamId == exam.Id).ToListAsync();
        return keys.Where(k => letters.Contains(k.Booklet)).GroupBy(k => k.Booklet).OrderBy(g => g.Key)
            .Select(g => g.MaxBy(k => k.Version)!).ToList();
    }

    // ------------------------------------------------------------------ Yardımcılar

    /// <summary>
    /// Kâğıdı denetler ve puanlar. Sorun varsa (OCR ile okunamayan kimlik, belirsiz işaret, mükerrer kayıt)
    /// kâğıt "Kontrol Gerekli" olarak işaretlenir ve puanlanmaz; kullanıcıdan eksik bilgiyi girmesi istenir.
    /// </summary>
    private async Task EvaluatePaperAsync(Exam exam, StudentExamPaper paper, AnswerParseResult parsed, bool reviewed)
    {
        // Numara OMR ile güvenle okunduysa ama el yazısı ad-soyad okunamadıysa (OCR), öğrenci sistemde kayıtlıysa
        // ad kayıttan alınır; kâğıt gereksiz yere kontrol kuyruğuna düşmez.
        if (StudentIdentityCheck.IsNumberReadable(paper.ReadStudentNumber)
            && !StudentIdentityCheck.IsNameReadable(paper.ReadStudentName))
        {
            var known = await db.StudentsOf(exam).Where(s => s.StudentNumber == paper.ReadStudentNumber)
                .Select(s => s.FullName).FirstOrDefaultAsync();
            if (known is not null) paper.ReadStudentName = known;
        }

        var problems = StudentIdentityCheck.FindProblems(paper.ReadStudentNumber, paper.ReadStudentName).ToList();
        var identityReadable = problems.Count == 0;

        var booklet = exam.BookletCount > 1 ? paper.Booklet : Booklets.First;
        if (booklet is null) problems.Add("Kitapçık türü okunamadı");
        var key = booklet is null ? [] : await QuestionKeysAsync(exam.Id, booklet.Value);

        if (ScoringEngine.CountUnclear(key, parsed.Marks) is > 0 and var unclear)
            problems.Add($"{unclear} soruda belirsiz işaret");

        paper.StudentId = null;
        paper.Student = null;
        paper.Result = null;

        if (identityReadable)
        {
            var duplicate = await db.StudentExamPapers.AnyAsync(p =>
                p.ExamId == exam.Id && p.Id != paper.Id && p.ReadStudentNumber == paper.ReadStudentNumber);

            if (duplicate)
            {
                problems.Add("Bu öğrenci numarası için bu sınavda zaten bir kâğıt var (mükerrer kayıt)");
            }
            else
            {
                var student = await db.StudentsOf(exam).FirstOrDefaultAsync(s => s.StudentNumber == paper.ReadStudentNumber);
                if (student is null)
                {
                    student = new Student
                    {
                        StudentNumber = paper.ReadStudentNumber!, FullName = paper.ReadStudentName!,
                        InstitutionId = await db.Courses.Where(c => c.Id == exam.CourseId).Select(c => c.InstitutionId).FirstAsync()
                    };
                    db.Students.Add(student);
                }
                paper.Student = student;
            }
        }

        if (problems.Count > 0)
        {
            paper.Status = PaperStatus.KontrolGerekli;
            paper.ReviewReason = string.Join("; ", problems);
            return;
        }

        var score = ScoringEngine.Evaluate(key, parsed.Marks, exam.ScoringMethod, exam.CancelRule);

        foreach (var q in score.Questions)
        {
            paper.Answers.Add(new StudentAnswer
            {
                QuestionNumber = q.Number, GivenOption = q.Given, CorrectOption = q.Correct, Evaluation = q.Evaluation
            });
        }

        paper.Result = new ExamResult
        {
            ExamId = exam.Id,
            CorrectCount = score.Correct,
            WrongCount = score.Wrong,
            BlankCount = score.Blank,
            Net = score.Net,
            Score = score.Score
        };
        paper.Status = reviewed ? PaperStatus.Dogrulandi : PaperStatus.Okundu;
        paper.ReviewReason = null;
    }

    private void AddExtraPages(int examId, int? paperId, int? keyId, ScanKind kind, ScanSource source,
        IReadOnlyList<string>? paths, string? userId)
    {
        if (paths is null) return;
        for (var i = 0; i < paths.Count; i++)
        {
            db.ScanRecords.Add(new ScanRecord
            {
                ExamId = examId, PaperId = paperId, AnswerKeyId = keyId, Kind = kind, Source = source,
                RawData = $"Ek sayfa {i + 2}", ImagePath = paths[i], CreatedById = userId
            });
        }
    }

    private static string? DescribeKeyProblems(AnswerParseResult parsed)
    {
        var parts = new List<string>();
        if (parsed.BlankCount > 0) parts.Add($"{parsed.BlankCount} soru boş");
        if (parsed.MultipleCount > 0) parts.Add($"{parsed.MultipleCount} soruda çoklu işaret");
        if (parsed.UnclearCount > 0) parts.Add($"{parsed.UnclearCount} soruda belirsiz işaret");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>Tek türlü sınavda kitapçık kaydedilmez; çok türlü sınavda sınavda olmayan harf "okunamadı" sayılır.</summary>
    private static char? BookletOf(Exam exam, char? booklet) =>
        exam.BookletCount > 1 && booklet is { } b && Booklets.Letters(exam.BookletCount).Contains(b) ? b : null;

    private static string? CleanNumber(string? value)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v.Length > 20 ? v[..20] : v;
    }

    private static string? CleanName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return v.Length > 100 ? v[..100] : v;
    }
}

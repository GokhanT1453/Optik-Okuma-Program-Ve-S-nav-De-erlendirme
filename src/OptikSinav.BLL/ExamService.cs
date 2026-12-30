using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.BLL.Freeform;
using OptikSinav.BLL.WordPapers;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.BLL.Workflow;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Sınav formunda girilenler. Sınavın adı yoktur; ders ve diğer seçimlerden oluşturulur.</summary>
public sealed record ExamInput(int? CourseId, ExamType ExamType, int? Sequence, string? TitleNote, DateTime ExamDate, int OptionCount,
    double TotalPoints, ScoringMethod ScoringMethod, SheetType SheetType, int BookletCount, int? FormTemplateId);

/// <summary>Düzenlenecek sınav; dersinin kurumu ve bölümüyle birlikte.</summary>
/// <param name="HasKey">Cevap anahtarı okutulmuş: seçenek sayısı, kâğıt türü ve optik şablonu artık değiştirilemez.</param>
public sealed record ExamDefinition(Exam Exam, bool HasKey);

/// <summary>Sınav sayfasında gösterilenler.</summary>
public class ExamOverview
{
    public Exam Exam { get; set; } = null!;

    /// <summary>Her kitapçığın son anahtarı (tek türlü sınavda en çok bir tane).</summary>
    public IReadOnlyList<AnswerKey> Keys { get; set; } = [];

    /// <summary>Kitapçık → iptal edilen soru numaraları.</summary>
    public ILookup<char, int> Cancelled { get; set; } = Array.Empty<int>().ToLookup(_ => Booklets.First);
    public bool HasBooklets => Exam.BookletCount > 1;
    public IReadOnlyList<char> MissingKeys => Booklets.Letters(Exam.BookletCount).Except(Keys.Select(k => k.Booklet)).ToList();
    public List<StudentExamPaper> Papers { get; set; } = [];
    public int PendingReviewCount { get; set; }

    /// <summary>Bir konuya bağlanmış soru sayısı.</summary>
    public int GroupedQuestions { get; set; }

    /// <summary>Serbest sınav kâğıdında soru haritası (PDF yüklenmediyse null).</summary>
    public FreeformMap? FreeformMap { get; set; }
    public bool KeyExists { get; set; }
    public bool IsFreeform => Exam.SheetType == SheetType.SerbestKagit;
    public bool IsTemplate => Exam.SheetType == SheetType.KayitliSablon;
    public bool IsWord => Exam.SheetType == SheetType.WordKagidi;

    /// <summary>Word'den hazırlanan kâğıtta soru sayısı; soru yapıştırılmadıysa 0.</summary>
    public int WordQuestionCount { get; set; }
}

/// <summary>Onaylı anahtarı düzeltme ve soru iptali ekranı.</summary>
public class KeyCorrectionForm
{
    public Exam Exam { get; set; } = null!;
    public List<ExamQuestion> Questions { get; set; } = [];
    public CancelRule Rule { get; set; }
    public int PaperCount { get; set; }
    public BookletOrder Order { get; set; } = null!;

    /// <summary>Bütün kitapçıkların soru sırası biliniyor: iptal yalnızca A kitapçığında işaretlenir.</summary>
    public bool Linked => Exam.BookletCount > 1 && Order.IsComplete;

    /// <summary>Şıklarının yeri hiçbir soruda değişmemiş kitapçıklar: düzeltilen şık oraya da taşınır.</summary>
    public IReadOnlySet<char> SameOptions
    {
        get
        {
            var first = Questions.Where(q => q.Booklet == Booklets.First).ToDictionary(q => q.Number, q => q.CorrectOption);
            return Questions.GroupBy(q => q.Booklet)
                .Where(g => g.All(q => first.GetValueOrDefault(Order.ToFirst(g.Key, q.Number) ?? 0) == q.CorrectOption))
                .Select(g => g.Key).ToHashSet();
        }
    }
}

/// <summary>
/// Sınavları bulma, oluşturma ve bilgilerini düzenleme. Okutma ve puanlama adımları <see cref="ExamProcessingService"/>'tedir.
/// Bütün aramalar yetkiye göre daraltılır: kullanıcının göremeyeceği sınav hiç yokmuş gibi null döner.
/// </summary>
public class ExamService(ApplicationDbContext db, CourseAccessService access, ExamProcessingService processing, AuditService audit)
{
    // ------------------------------------------------------------------ Bulma

    public Task<List<Exam>> ListAsync(ClaimsPrincipal user, int? courseId = null, ExamStatus? status = null, bool withTemplates = false)
    {
        var exams = access.Exams(user).Include(e => e.Course).AsNoTracking();
        if (withTemplates) exams = exams.Include(e => e.FormTemplate);
        if (courseId is not null) exams = exams.Where(e => e.CourseId == courseId);
        if (status is not null) exams = exams.Where(e => e.Status == status);
        return exams.OrderByDescending(e => e.ExamDate).ThenByDescending(e => e.Id).ToListAsync();
    }

    /// <summary>Sınav, dersi ve optik şablonuyla; yalnızca göstermek için (değişiklik kaydedilmez).</summary>
    public Task<Exam?> FindAsync(ClaimsPrincipal user, int id) =>
        access.Exams(user).Include(e => e.Course).Include(e => e.FormTemplate).AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);

    /// <summary>Üzerinde işlem yapılacak sınav; servislerin yaptığı değişiklikler kaydedilir.</summary>
    public Task<Exam?> FindForUpdateAsync(ClaimsPrincipal user, int id) =>
        access.Exams(user).Include(e => e.Course).Include(e => e.FormTemplate).FirstOrDefaultAsync(e => e.Id == id);

    public Task<bool> ExistsAsync(ClaimsPrincipal user, int id) => access.Exams(user).AnyAsync(e => e.Id == id);

    public Task<bool> HasKeyAsync(int examId) => db.AnswerKeys.AnyAsync(k => k.ExamId == examId);

    public async Task<ExamOverview?> OverviewAsync(ClaimsPrincipal user, int id)
    {
        if (await FindAsync(user, id) is not { } exam) return null;
        return new ExamOverview
        {
            Exam = exam,
            Keys = await processing.LatestKeysAsync(exam),
            Cancelled = (await db.ExamQuestions.Where(q => q.ExamId == id && q.IsCancelled).OrderBy(q => q.Number)
                .Select(q => new { q.Booklet, q.Number }).ToListAsync()).ToLookup(q => q.Booklet, q => q.Number),
            Papers = await db.StudentExamPapers.Include(p => p.Result).Include(p => p.Student)
                .Where(p => p.ExamId == id).OrderByDescending(p => p.Id).AsNoTracking().ToListAsync(),
            PendingReviewCount = await processing.PendingReviewCountAsync(id),
            GroupedQuestions = await db.ExamQuestionTopics.CountAsync(q => q.ExamId == id && q.QuestionNumber <= exam.QuestionCount),
            FreeformMap = FreeformService.MapOf(exam),
            WordQuestionCount = exam.SheetType == SheetType.WordKagidi && await db.WordPapers.AsNoTracking().FirstOrDefaultAsync(p => p.ExamId == id) is { } word
                ? WordPaperService.Parse(word).Questions.Count : 0,
            KeyExists = await HasKeyAsync(id)
        };
    }

    public async Task<KeyCorrectionForm> CorrectionFormAsync(Exam exam) => new()
    {
        Exam = exam,
        Questions = await db.ExamQuestions.Where(q => q.ExamId == exam.Id).OrderBy(q => q.Booklet).ThenBy(q => q.Number).AsNoTracking().ToListAsync(),
        Rule = exam.CancelRule,
        PaperCount = await db.ExamResults.CountAsync(r => r.ExamId == exam.Id),
        Order = BookletOrder.Of(exam)
    };

    // ------------------------------------------------------------------ Oluşturma ve düzenleme

    public async Task<ExamDefinition?> FindDefinitionAsync(ClaimsPrincipal user, int id)
    {
        var exam = await access.Exams(user).Include(e => e.Course.Institution).Include(e => e.Course.Department).FirstOrDefaultAsync(e => e.Id == id);
        return exam is null ? null : new ExamDefinition(exam, await HasKeyAsync(id));
    }

    /// <summary>Formdaki seçimlerden oluşacak ad; kayıtta aynı kural yeniden uygulanır. Ders kullanıcının değilse null.</summary>
    public async Task<string?> PreviewTitleAsync(ClaimsPrincipal user, ExamInput input) =>
        await FindCourseAsync(user, input.CourseId) is { } course ? TitleOf(input, course) : null;

    /// <param name="course">Kurumu ve bölümü yüklenmiş ders.</param>
    public static string TitleOf(ExamInput input, Course course) => ExamNaming.Compose(course.Institution?.Name ?? course.Department?.University,
        course.Department?.Name, course.Name, input.ExamType, input.Sequence, input.TitleNote);

    /// <summary>Formdaki hatalar; kayıt da aynı denetimi yapar. Yalnızca başka alanlar yüzünden kayda geçilemiyorsa gerekir.</summary>
    /// <param name="current">Düzenlenen sınav; yeni sınavda null.</param>
    public async Task<IReadOnlyList<FieldError>> ValidateAsync(ClaimsPrincipal user, ExamInput input, ExamDefinition? current = null) =>
        (await CheckAsync(user, input, current)).Errors;

    public async Task<SaveResult> CreateAsync(ClaimsPrincipal user, ExamInput input)
    {
        var (errors, course, template) = await CheckAsync(user, input, null);
        if (errors.Count > 0) return SaveResult.Invalid(errors);

        var exam = new Exam
        {
            CourseId = course!.Id,
            Title = TitleOf(input, course),
            ExamType = input.ExamType,
            Sequence = input.Sequence,
            TitleNote = NoteOf(input),
            ExamDate = input.ExamDate.Date,
            OptionCount = OptionCountOf(input, template, null),
            TotalPoints = input.TotalPoints,
            ScoringMethod = input.ScoringMethod,
            SheetType = input.SheetType,
            BookletCount = BookletCountOf(input),
            FormTemplateId = template?.Id,
            CreatedById = user.FindFirstValue(ClaimTypes.NameIdentifier)
        };
        db.Exams.Add(exam);
        await db.SaveChangesAsync();
        audit.Add("SinavOlusturuldu", nameof(Exam), exam.Id,
            $"{course.Code}: {exam.Title}" + (template is null ? "" : $" (şablon: {template.Name})"));
        await db.SaveChangesAsync();

        return OperationResult.Ok("Sınav taslak olarak oluşturuldu. " + exam.SheetType switch
        {
            SheetType.WordKagidi => "Şimdi sorularınızı yapıştırın.",
            SheetType.SerbestKagit => "Şimdi soru kâğıdınızı kaydedin.",
            _ => "Bilgileri kontrol edip 'Tanımı Tamamla' adımına geçin."
        }, exam.Id);
    }

    public async Task<SaveResult> UpdateAsync(ClaimsPrincipal user, ExamDefinition current, ExamInput input)
    {
        var (errors, course, template) = await CheckAsync(user, input, current);
        if (errors.Count > 0) return SaveResult.Invalid(errors);

        var exam = current.Exam;
        ExamWorkflow.Apply(exam.Status, ExamAction.TanimiDuzenle);

        exam.Title = TitleOf(input, course!);
        exam.ExamType = input.ExamType;
        exam.Sequence = input.Sequence;
        exam.TitleNote = NoteOf(input);
        exam.ExamDate = input.ExamDate.Date;
        var optionCount = OptionCountOf(input, template, exam);
        if (optionCount < exam.OptionCount)
        {
            exam.OptionCount = optionCount;
            QuestionPaperService.TrimOptions(exam);
        }
        exam.OptionCount = optionCount;
        exam.TotalPoints = input.TotalPoints;
        exam.ScoringMethod = input.ScoringMethod;
        exam.SheetType = input.SheetType;
        exam.BookletCount = BookletCountOf(input);
        exam.FormTemplateId = template?.Id;
        audit.Add("SinavGuncellendi", nameof(Exam), exam.Id, exam.Title);
        await db.SaveChangesAsync();
        return OperationResult.Ok("Sınav bilgileri güncellendi.", exam.Id);
    }

    private async Task<(List<FieldError> Errors, Course? Course, FormTemplate? Template)> CheckAsync(ClaimsPrincipal user, ExamInput input, ExamDefinition? current)
    {
        var errors = new List<FieldError>();
        var course = current?.Exam.Course ?? await FindCourseAsync(user, input.CourseId);
        if (course is null) errors.Add(new(nameof(input.CourseId), "Listeden bir ders seçin."));
        else
        {
            // Ad elle yazılmadığı için aynı seçimler aynı adı verir; ayırt etmek için sıra veya ek bilgi istenir.
            // Yalnızca kendi sınavlarında aranır: aynı derse atanan başka birinin sınavı olduğu buradan anlaşılmasın.
            var (title, examId) = (TitleOf(input, course), current?.Exam.Id);
            if (await access.Exams(user).AnyAsync(e => e.CourseId == course.Id && e.Id != examId && e.Title == title))
                errors.Add(new(nameof(Exam.Title), "Bu derste aynı adlı bir sınavınız var. \"Kaçıncı\" veya \"Ek Bilgi\" alanıyla ayırın."));
        }

        var template = input.SheetType != SheetType.KayitliSablon || input.FormTemplateId is null ? null
            : await access.Templates(user).AsNoTracking().FirstOrDefaultAsync(t => t.Id == input.FormTemplateId);
        if (input.SheetType == SheetType.KayitliSablon && TemplateProblem(template, current?.Exam.FormTemplateId) is { } problem)
        {
            errors.Add(new(nameof(input.FormTemplateId), problem));
            template = null;
        }

        if (current is { HasKey: true, Exam: var exam })
        {
            if (OptionCountOf(input, template, exam) != exam.OptionCount)
                errors.Add(new(nameof(input.OptionCount), "Cevap anahtarı okutulduktan sonra seçenek sayısı değiştirilemez."));
            if (input.SheetType != exam.SheetType)
                errors.Add(new(nameof(input.SheetType), "Cevap anahtarı okutulduktan sonra kâğıt türü değiştirilemez."));
            if (template?.Id != exam.FormTemplateId)
                errors.Add(new(nameof(input.FormTemplateId), "Cevap anahtarı okutulduktan sonra optik şablonu değiştirilemez."));
        }
        return (errors, course, template);
    }

    /// <param name="currentId">Sınavın kayıtlı şablonu; pasife alınmış olsa da kalabilir.</param>
    private static string? TemplateProblem(FormTemplate? template, int? currentId) =>
        template is null ? "Optik şablonu seçiniz."
        : !template.IsReady ? "Bu şablonun alanları henüz tanımlanmamış (Şablonlar sayfasından düzenleyin)."
        : !template.IsActive && template.Id != currentId ? "Bu şablon pasif; yeni sınavlarda kullanılamaz."
        : template.OptionCount is < 2 or > 5 ? "Şablonun şık sayısı 2-5 arasında olmalı."
        : null;

    private Task<Course?> FindCourseAsync(ClaimsPrincipal user, int? courseId) =>
        access.Courses(user).Include(c => c.Institution).Include(c => c.Department).AsNoTracking().FirstOrDefaultAsync(c => c.Id == courseId);

    /// <summary>Word'den hazırlanan kâğıtta seçenek sayısı sorulardan gelir (anahtar onaylanırken yazılır), kayıtlı şablonda şablondan.</summary>
    private static int OptionCountOf(ExamInput input, FormTemplate? template, Exam? current) =>
        input.SheetType == SheetType.WordKagidi ? current?.OptionCount ?? 5 : template?.OptionCount ?? input.OptionCount;

    /// <summary>Soruları kâğıdın üzerinde olan sınavda kitapçık türü yoktur: soruların sırası tektir.</summary>
    private static int BookletCountOf(ExamInput input) => input.SheetType is SheetType.SerbestKagit or SheetType.WordKagidi ? 1 : input.BookletCount;

    private static string? NoteOf(ExamInput input) => ExamNaming.Clean(input.TitleNote) is { Length: > 0 } note ? note : null;
}

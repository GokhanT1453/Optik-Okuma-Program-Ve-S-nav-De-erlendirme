using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.BLL.Workflow;
using OptikSinav.Omr;
using OptikSinav.DAL;

namespace OptikSinav.BLL.WordPapers;

/// <summary>
/// Ekrandan gelen değişiklik: yalnızca değişen alanlar doludur. Question ve Sign, doğru şıkkı seçilen sorudur (0'dan; Sign,
/// kullanıcının gördüğü sorunun hâlâ o sırada olduğunu gösterir).
/// </summary>
public sealed record WordPaperEdit(Guid Version, List<PaperBlock>? Blocks = null, int? Columns = null, int? Question = null, string? Sign = null, string? Answer = null);

/// <summary>Elle seçilmiş doğru şık. Auto: seçildiği sırada yazıdan anlaşılan cevap; o değişirse seçim geçersizdir.</summary>
public sealed record PaperPick(int Index, int Count, string Sign, string Stem, string Option, char? Auto);

/// <summary>Kâğıdın son hali: ayrılan sorular, doğru şıklar ve yerleşim.</summary>
public sealed record WordPaperView(WordPaper Paper, ParsedPaper Parsed, IReadOnlyList<char?> Answers, int PageCount)
{
    public int Open => Answers.Count(a => a is null);

    /// <summary>Kâğıt indirildikten sonra sorular değişti.</summary>
    public bool IsStale => Paper.PrintedRevision is { } printed && printed != Parsed.Revision;

    /// <summary>Kâğıt basılabilir: soru var ve hata yok.</summary>
    public bool CanPrint => Parsed.Questions.Count > 0 && !Parsed.HasErrors && PageCount <= WordPaperService.MaxPages;
}

/// <summary>Word'den yapıştırılan sorularla sınav kâğıdı hazırlama, basma ve cevap anahtarını onaylama.</summary>
public class WordPaperService(ApplicationDbContext db, ExamProcessingService processing, AuditService audit, WordPaperStore store)
{
    public const int MaxPages = 20;
    private const int PreviewDpi = 144;

    public Task<WordPaper?> FindAsync(int examId) => db.WordPapers.FirstOrDefaultAsync(p => p.ExamId == examId);

    // ------------------------------------------------------------------ Sorular ve cevaplar

    public static ParsedPaper Parse(WordPaper paper) => QuestionParser.Parse(PaperContent.FromJson(paper.ContentJson));

    /// <summary>Doğru şıklar: elle seçilen, yoksa yazıdan anlaşılan; ikisi de yoksa null.</summary>
    public static IReadOnlyList<char?> AnswersOf(WordPaper paper, ParsedPaper parsed) => Resolve(parsed, PicksOf(paper)).Answers;

    /// <summary>Cevap anahtarı ("ABCD…"); doğru şıkkı seçilmemiş soru varsa veya kâğıt hazır değilse null.</summary>
    public static string? KeyOf(WordPaper? paper)
    {
        if (paper is null || Parse(paper) is not { Questions.Count: > 0, HasErrors: false } parsed) return null;
        var answers = AnswersOf(paper, parsed);
        return answers.Contains(null) ? null : string.Concat(answers);
    }

    public WordPaperView View(Exam exam, WordPaper paper)
    {
        var parsed = Parse(paper);
        using var composer = Compose(exam, paper, parsed);
        return new WordPaperView(paper, parsed, AnswersOf(paper, parsed), composer.PageCount);
    }

    private static List<PaperPick> PicksOf(WordPaper paper) => JsonSerializer.Deserialize<List<PaperPick>>(paper.PicksJson) ?? [];

    /// <summary>
    /// Elle seçilen şıkları yazının yeni halinde bulur. Araya soru eklenince seçim sorusuyla birlikte kayar; sorunun yazımı
    /// düzeltilince kalır; şıkların sırası değişince seçilen metnin yeni harfine geçer. Emin olunamayan seçim bırakılır:
    /// yanlış anahtar vermektense "seçilmedi" görünmesi iyidir.
    /// </summary>
    private static (IReadOnlyList<char?> Answers, List<PaperPick> Picks) Resolve(ParsedPaper parsed, IReadOnlyList<PaperPick> picks)
    {
        var questions = parsed.Questions;
        var answers = questions.Select(q => q.Key).ToArray();
        var signs = questions.Select(q => q.Signature).ToList();
        var kept = new List<PaperPick>();
        var taken = new HashSet<int>();
        foreach (var pick in picks)
        {
            var same = Enumerable.Range(0, questions.Count).Where(i => signs[i] == pick.Sign && !taken.Contains(i)).ToList();
            var index = same.Contains(pick.Index) ? pick.Index : same.Count > 0 ? same[0]
                : pick.Count == questions.Count && pick.Index < questions.Count && !taken.Contains(pick.Index)
                  && picks.All(p => p.Sign != signs[pick.Index]) && Alike(pick.Stem, StemOf(questions[pick.Index])) ? pick.Index : -1;
            if (index < 0 || questions[index].Key != pick.Auto) continue;
            var option = questions[index].Options.FindIndex(o => QuestionParser.Mark(o) == pick.Option);
            if (option < 0) continue;
            taken.Add(index);
            answers[index] = (char)('A' + option);
            kept.Add(PickOf(parsed, index, option));
        }
        return (answers, kept);
    }

    private static PaperPick PickOf(ParsedPaper parsed, int index, int option)
    {
        var q = parsed.Questions[index];
        return new PaperPick(index, parsed.Questions.Count, q.Signature, StemOf(q), QuestionParser.Mark(q.Options[option]), q.Key);
    }

    private static string StemOf(PaperQuestion q)
    {
        var text = string.Join(' ', q.Body.Select(b => b.Plain));
        return text.Length > 300 ? text[..300] : text;
    }

    /// <summary>İki soru metninin sözcüklerinin çoğu aynı: yalnızca yazımı düzeltilmiş.</summary>
    private static bool Alike(string a, string b)
    {
        HashSet<string> x = [.. a.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)], y = [.. b.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
        return x.Count > 0 && x.Count(y.Contains) * 2 >= Math.Max(x.Count, y.Count);
    }

    // ------------------------------------------------------------------ Düzenleme

    public async Task<OperationResult> SaveAsync(Exam exam, WordPaperEdit edit)
    {
        if (Refusal(exam) is { } refusal) return refusal;
        var paper = await FindAsync(exam.Id);
        if ((paper?.Version ?? Guid.Empty) != edit.Version) return OperationResult.Fail("Bu sınavın soruları başka bir pencerede değiştirilmiş. Sayfayı yenileyip yeniden deneyin.");
        if (paper is null) db.WordPapers.Add(paper = new WordPaper { ExamId = exam.Id });

        if (edit.Blocks is not null)
        {
            if (PaperContent.Clean(edit.Blocks, file => store.Find(exam.Id, file) is not null) is not { } clean)
                return OperationResult.Fail("Yapıştırılan yazı bir sınav kâğıdı için çok uzun. Yalnızca soruları yapıştırın.");
            paper.ContentJson = PaperContent.ToJson(clean);
        }
        if (edit.Columns is { } columns) paper.Columns = columns == 1 ? 1 : 2;

        var parsed = Parse(paper);
        var picks = Resolve(parsed, PicksOf(paper)).Picks;
        if (edit.Question is { } index)
        {
            if (parsed.Questions.ElementAtOrDefault(index) is not { } q || q.Signature != edit.Sign)
                return OperationResult.Fail("Sorular bu sırada değişti. Doğru şıkkı yeniden seçin.");
            var option = edit.Answer is { Length: 1 } letter ? letter[0] - 'A' : -1;
            if (option < 0 || option >= q.Options.Count) return OperationResult.Fail("Bu soruda böyle bir şık yok.");
            picks.RemoveAll(p => p.Index == index);
            if (q.Key != 'A' + option) picks.Add(PickOf(parsed, index, option));
        }
        paper.PicksJson = JsonSerializer.Serialize(picks);
        paper.UpdatedAt = DateTime.UtcNow;
        paper.Version = Guid.NewGuid();
        await db.SaveChangesAsync();
        return OperationResult.Ok("Kaydedildi.");
    }

    public async Task<(StoredPicture? Picture, string? Error)> AddPictureAsync(Exam exam, byte[] data) =>
        Refusal(exam) is { } refusal ? (null, refusal.Message) : (await store.SaveAsync(exam.Id, data), null);

    private static OperationResult? Refusal(Exam exam) =>
        exam.SheetType != SheetType.WordKagidi ? OperationResult.Fail("Bu sınavın kâğıdı Word'den yapıştırılarak hazırlanmıyor.")
        : !ExamWorkflow.CanPerform(exam.Status, ExamAction.TanimiDuzenle) ? OperationResult.Fail("Cevap anahtarı onaylandıktan sonra sorular değiştirilemez. Önce sınav sayfasından anahtarı yeniden açın.")
        : null;

    /// <summary>
    /// Kâğıt bitti: doğru şıklar cevap anahtarı olarak kaydedilip onaylanır, öğrenci kâğıtları okutulabilir. Ayrıca anahtar
    /// okutulmaz. Sınavın durumu her adımda aynı iş akışı kurallarından geçer.
    /// </summary>
    public async Task<OperationResult> StartAsync(Exam exam, string? userId)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.TanimiDuzenle);
        if (Refusal(exam) is { } refusal) return refusal;
        if (await FindAsync(exam.Id) is not { } paper || View(exam, paper) is not { Parsed.Questions.Count: > 0 } view) return OperationResult.Fail("Önce soruları yapıştırın.");
        if (view.Parsed.Notes.FirstOrDefault(n => n.Kind == NoteKind.Error) is { } problem) return OperationResult.Fail(problem.Text);
        if (!view.CanPrint) return OperationResult.Fail(TooLong(view.PageCount));
        var open = view.Answers.Select((a, i) => (a, No: i + 1)).Where(x => x.a is null).Select(x => x.No).ToList();
        if (open.Count > 0) return OperationResult.Fail($"{open.Count} sorunun doğru şıkkı seçilmedi: {string.Join(", ", open.Take(10))}{(open.Count > 10 ? "…" : "")}.");

        exam.OptionCount = Math.Max(2, view.Parsed.OptionCount);
        exam.BookletCount = 1;
        if (exam.Status == ExamStatus.Taslak && await processing.CompleteDefinitionAsync(exam) is { Succeeded: false } incomplete) return incomplete;
        var answers = string.Concat(view.Answers);
        if ((await processing.LatestKeyAsync(exam.Id))?.Answers != answers
            && await processing.ScanAnswerKeyAsync(exam, answers, ScanSource.ManuelGiris, null, userId) is { Succeeded: false } refused) return refused;
        var result = await processing.ApproveAnswerKeyAsync(exam, userId);
        if (!result.Succeeded) return result;

        store.DeleteUnused(exam.Id, PicturesOf(PaperContent.FromJson(paper.ContentJson)).ToHashSet());
        var ready = $"Sınav kâğıdı ve cevap anahtarı hazır: {answers.Length} soru, {view.PageCount} sayfa.";
        return view.IsStale
            ? OperationResult.Warn($"{ready} Sorular, kâğıdı indirdikten sonra değişti: basmadan önce yeniden indirin.")
            : OperationResult.Ok($"{ready} Öğrenci kâğıtlarını okutabilirsiniz.");
    }

    public static string TooLong(int pages) => $"Kâğıt {pages} sayfa tutuyor; en çok {MaxPages} sayfa olabilir. Yalnızca soruları yapıştırdığınızı denetleyin.";

    private static IEnumerable<string> PicturesOf(IEnumerable<PaperBlock> blocks) => blocks.SelectMany(b =>
        (b.Runs ?? []).Select(r => r.Image).OfType<string>().Concat((b.Rows ?? []).SelectMany(r => r).SelectMany(PicturesOf)));

    // ------------------------------------------------------------------ Kâğıt

    private PaperComposer Compose(Exam exam, WordPaper paper, ParsedPaper parsed) =>
        new(parsed, HeaderOf(exam, parsed), paper.Columns, file => store.Load(exam.Id, file));

    /// <summary>Kâğıdın başlığı: sınav adı, üniversite ve bölüm üst satırda, ders ve sınav türü alt satırda olacak şekilde bölünür.</summary>
    private static QuestionSheetHeader HeaderOf(Exam exam, ParsedPaper parsed)
    {
        var last = ExamNaming.Compose(null, null, exam.Course.Name, exam.ExamType, exam.Sequence, exam.TitleNote);
        var split = exam.Title.Length > last.Length && exam.Title.EndsWith(last, StringComparison.Ordinal);
        return new QuestionSheetHeader(split ? exam.Title[..^last.Length].TrimEnd(' ', ',') : "", split ? last : exam.Title, exam.Id, parsed.Revision);
    }

    /// <summary>Ekrandaki sayfa görüntüsü; öyle bir sayfa yoksa null.</summary>
    /// <param name="filled">Öğrencinin doldurduğu hali gösteren örnek (ad ve numara uydurmadır).</param>
    public byte[]? PagePng(Exam exam, WordPaper paper, int page, bool filled)
    {
        var parsed = Parse(paper);
        using var composer = Compose(exam, paper, parsed);
        if (page < 1 || page > Math.Min(composer.PageCount, MaxPages)) return null;
        return composer.Png(page, PreviewDpi, filled ? new QuestionSheetFill(Sample(parsed, AnswersOf(paper, parsed)), "2024101057", "Elif Yılmaz", "A") : null);
    }

    /// <summary>Örnek öğrencinin cevapları: her altı sorudan birinde yanlış şık, cevabı seçilmemiş soruda boş.</summary>
    private static string Sample(ParsedPaper parsed, IReadOnlyList<char?> answers) => string.Concat(answers.Select((a, i) =>
        a is not { } letter ? '-' : i % 6 == 4 ? (char)('A' + (letter - 'A' + 1) % parsed.Questions[i].Options.Count) : letter));

    /// <summary>Basılacak dosya (PDF veya Word). Doğru cevapların hiçbiri dosyada yoktur.</summary>
    /// <returns>Kâğıt basılacak durumda değilse Error dolu gelir.</returns>
    public async Task<(byte[]? File, string? Error)> BuildAsync(Exam exam, bool word)
    {
        if (exam.SheetType != SheetType.WordKagidi) return (null, "Bu sınavın kâğıdı Word'den yapıştırılarak hazırlanmıyor.");
        if (await FindAsync(exam.Id) is not { } paper || Parse(paper) is not { Questions.Count: > 0 } parsed) return (null, "Önce soruları yapıştırın.");
        if (parsed.Notes.FirstOrDefault(n => n.Kind == NoteKind.Error) is { } problem) return (null, problem.Text);

        using var composer = Compose(exam, paper, parsed);
        if (composer.PageCount > MaxPages) return (null, TooLong(composer.PageCount));
        var file = word ? WordExporter.Build(parsed, HeaderOf(exam, parsed), composer, f => store.Load(exam.Id, f)) : composer.Pdf();
        paper.PrintedRevision = parsed.Revision;
        audit.Add("SinavKagidiIndirildi", nameof(Exam), exam.Id, $"{(word ? "Word" : "PDF")}, {parsed.Questions.Count} soru, {composer.PageCount} sayfa");
        await db.SaveChangesAsync();
        return (file, null);
    }

    // ------------------------------------------------------------------ Okuma

    /// <summary>Öğrencinin doldurduğu kâğıdın ilk sayfası. Sorular basıldıktan sonra değiştiyse uyarır, soru sayısı değiştiyse okumaz.</summary>
    /// <exception cref="OmrException">Kâğıt okunamadığında; ileti kullanıcıya gösterilir.</exception>
    public async Task<(OmrReadResult Omr, IReadOnlyList<string> Warnings)> ReadAsync(Exam exam, byte[] jpeg)
    {
        var parsed = await db.WordPapers.AsNoTracking().FirstOrDefaultAsync(p => p.ExamId == exam.Id) is { } paper ? Parse(paper) : null;
        if (parsed is not { Questions.Count: > 0 } || exam.QuestionCount != parsed.Questions.Count) throw new OmrException("Bu sınavın soruları kayıtlı değil. Sınav sayfasından kâğıdı hazırlayıp anahtarı onaylayın.");

        OmrReadResult omr;
        try
        {
            omr = QuestionSheetReader.Read(jpeg, parsed.Questions.Count, exam.OptionCount, [.. parsed.Questions.Select(q => q.Options.Count)]);
        }
        catch (OmrException ex)
        {
            throw new OmrException(ex.Message + " Yalnızca ilk sayfa okutulur; soruların devam ettiği sayfaları çekmeyin.");
        }
        if (omr.ExamMismatch(exam.Id) is { } other) throw new OmrException(other);
        if (omr.Qr is { } qr && qr.QuestionCount != parsed.Questions.Count)
            throw new OmrException($"Bu kâğıt, sorular değiştirilmeden önce basılmış: kâğıtta {qr.QuestionCount}, sınavda {parsed.Questions.Count} soru var. Cevaplarını elle girin.");
        return (omr, omr.Qr is { } code && code.Revision != parsed.Revision ? [StaleSheet] : []);
    }

    public const string StaleSheet = "Bu kâğıt, sorular değiştirilmeden önce basılmış. Soruların veya şıkların sırası değiştiyse sonuç yanlış olabilir; kâğıtla karşılaştırın.";
}

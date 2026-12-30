using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;
using OptikSinav.BLL.Workflow;

namespace OptikSinav.BLL;

/// <summary>Bir kitapçığın düzeltilmiş hali: her sorunun doğru şıkkı ve iptal edilen soru numaraları.</summary>
public sealed record KeyCorrection(string Answers, IReadOnlySet<int> Cancelled);

/// <summary>Kâğıtlar okutulduktan sonra anahtar düzeltme, soru iptali ve kitapçıkların soru sırası.</summary>
public partial class ExamProcessingService
{
    /// <summary>
    /// Onaylı anahtarı düzeltir ve puanlanmış kâğıtları yeni anahtara göre yeniden puanlar. Öğrencilerin okunan işaretlerine
    /// dokunulmaz. Kontrol kuyruğundaki kâğıtlar yeniden denetlenir: belirsiz işaret iptal edilen sorudaysa kâğıt kuyruktan çıkar.
    /// </summary>
    public async Task<OperationResult> CorrectKeyAsync(Exam exam, IReadOnlyDictionary<char, KeyCorrection> corrections, CancelRule rule, string? userId)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.AnahtarDuzelt);
        if (!Enum.IsDefined(rule)) return OperationResult.Fail("Geçersiz iptal kuralı.");

        await using var tx = await db.Database.BeginTransactionAsync();

        var letters = Booklets.Letters(exam.BookletCount);
        var questions = await db.ExamQuestions.Where(q => q.ExamId == exam.Id).OrderBy(q => q.Booklet).ThenBy(q => q.Number).ToListAsync();
        var order = Entities.BookletOrder.Of(exam);
        var count = exam.QuestionCount ?? 0;
        var valid = new List<(char Letter, List<ExamQuestion> Rows, AnswerParseResult Key, HashSet<int> Cancelled)>();
        string Prefix(char letter) => exam.BookletCount > 1 ? $"{letter} kitapçığı: " : "";

        foreach (var letter in letters)
        {
            var rows = questions.Where(q => q.Booklet == letter).ToList();
            var prefix = Prefix(letter);
            if (!corrections.TryGetValue(letter, out var correction) || rows.Count != count)
                return OperationResult.Fail($"{prefix}Anahtar eksik geldi. Sayfayı yenileyip yeniden deneyin.");

            var parsed = AnswerSheetParser.Parse(correction.Answers, exam.OptionCount);
            if (!parsed.Success) return OperationResult.Fail(prefix + parsed.Error);
            if (parsed.Marks.Count != count) return OperationResult.Fail($"{prefix}Anahtar {count} soru içermeli ({parsed.Marks.Count} geldi).");
            if (DescribeKeyProblems(parsed) is { } problems) return OperationResult.Fail($"{prefix}Her sorunun doğru şıkkı seçilmeli ({problems}).");

            // Soru sırası biliniyorsa A'da iptal edilen soru diğer kitapçıklarda da aynı sorudur.
            var cancelled = letter != Booklets.First && order.IsComplete
                ? Enumerable.Range(1, count).Where(n => corrections[Booklets.First].Cancelled.Contains(order.ToFirst(letter, n) ?? 0)).ToHashSet()
                : correction.Cancelled.Where(n => n >= 1 && n <= count).ToHashSet();
            if (cancelled.Count == count) return OperationResult.Fail("Soruların tamamı iptal edilemez; en az bir geçerli soru kalmalı.");
            valid.Add((letter, rows, parsed, cancelled));
        }

        // Bütün kitapçıklar geçerliyse uygulanır; hatada hiçbir kayıt değişmiş olmaz.
        var changes = new List<string>();
        var changedKeys = new List<(char Booklet, string Answers)>();
        foreach (var (letter, rows, parsed, cancelled) in valid)
        {
            var prefix = Prefix(letter);
            var points = PointsOf(exam.TotalPoints, count, cancelled, rule);
            for (var i = 0; i < count; i++)
            {
                var (row, option, isCancelled) = (rows[i], parsed.Marks[i].Option!.Value, cancelled.Contains(rows[i].Number));
                if (row.CorrectOption != option) changes.Add($"{prefix}{row.Number}. soru {row.CorrectOption} → {option}");
                if (row.IsCancelled != isCancelled) changes.Add($"{prefix}{row.Number}. soru {(isCancelled ? "iptal edildi" : "iptali geri alındı")}");
                (row.CorrectOption, row.IsCancelled, row.Points) = (option, isCancelled, points[i]);
            }
            if (rows.Any(row => db.Entry(row).Property(q => q.CorrectOption).IsModified)) changedKeys.Add((letter, parsed.Normalized));
        }

        if (valid.Any(v => v.Cancelled.Count > 0) && exam.CancelRule != rule) changes.Add($"iptal kuralı: {rule.GetDisplayName()}");
        if (changes.Count == 0) return OperationResult.Warn("Anahtarda bir değişiklik yok; puanlara dokunulmadı.");
        exam.CancelRule = rule;

        if (changedKeys.Count > 0)
        {
            var keys = await db.AnswerKeys.Where(k => k.ExamId == exam.Id).ToListAsync();
            var version = keys.Count == 0 ? 0 : keys.Max(k => k.Version);
            foreach (var (letter, answers) in changedKeys)
            {
                foreach (var old in keys.Where(k => k.Booklet == letter)) old.IsApproved = false;
                db.AnswerKeys.Add(new AnswerKey
                {
                    ExamId = exam.Id, Booklet = letter, Version = ++version, Answers = answers, CreatedById = userId,
                    IsApproved = true, ApprovedAt = DateTime.UtcNow, ApprovedById = userId
                });
            }
        }
        await db.SaveChangesAsync();

        var (rescored, changedScores, before, after) = await RescoreAsync(exam);
        var released = await RecheckQueueAsync(exam);

        var detail = string.Join("; ", changes);
        audit.Add("CevapAnahtariDuzeltildi", nameof(Exam), exam.Id, detail.Length > 1500 ? detail[..1500] + "…" : detail);
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        var message = rescored == 0
            ? "Değişiklik kaydedildi. Okutulacak kâğıtlar yeni anahtara göre puanlanacak."
            : $"Değişiklik kaydedildi, {rescored} kâğıt yeniden puanlandı. " + (changedScores == 0
                ? "Hiçbir öğrencinin puanı değişmedi."
                : $"{changedScores} öğrencinin puanı değişti; sınıf ortalaması {before:0.##} → {after:0.##}.");
        if (released > 0) message += $" Kontrol kuyruğundaki {released} kâğıt da puanlandı.";
        return OperationResult.Ok(message);
    }

    /// <summary>
    /// B, C, D kitapçıklarının soru sırasını kaydeder. Puanlar bundan etkilenmez; konu analizi ve soru başarısı bütün kitapçıklar
    /// için birlikte hesaplanabilir. Boş bırakılan kitapçığın sırası silinir.
    /// </summary>
    public async Task<OperationResult> SaveBookletOrderAsync(Exam exam, IReadOnlyDictionary<char, string?> texts)
    {
        if (exam.BookletCount < 2) return OperationResult.Fail("Bu sınavda kitapçık türü yok.");
        if (exam.QuestionCount is not > 0) return OperationResult.Fail("Önce cevap anahtarlarını okutun; soru sayısı oradan belirlenir.");

        var orders = new Dictionary<char, int[]>();
        foreach (var letter in Booklets.Letters(exam.BookletCount).Skip(1))
        {
            if (!texts.TryGetValue(letter, out var text) || string.IsNullOrWhiteSpace(text)) continue;
            if (Entities.BookletOrder.Parse(text, exam.QuestionCount.Value, out var error) is not { } parsed)
                return OperationResult.Fail($"{letter} kitapçığı: {error}");
            orders[letter] = parsed;
        }

        exam.BookletOrder = Entities.BookletOrder.Serialize(orders);
        audit.Add("KitapcikSirasiKaydedildi", nameof(Exam), exam.Id, exam.BookletOrder ?? "silindi");
        await db.SaveChangesAsync();
        if (orders.Count == 0) return OperationResult.Ok("Soru sırası silindi.");

        // Denetim: yalnızca soruların yeri değiştiyse doğru şık her kitapçıkta aynıdır; farklılık yazım hatasına işaret edebilir.
        var questions = (await db.ExamQuestions.Where(q => q.ExamId == exam.Id).AsNoTracking().ToListAsync()).ToDictionary(q => (q.Booklet, q.Number));
        var notes = new List<string>();
        var cancelMismatch = false;
        foreach (var (letter, numbers) in orders)
        {
            var pairs = numbers.Select((first, i) => (Own: questions.GetValueOrDefault((letter, i + 1)), First: questions.GetValueOrDefault((Booklets.First, first))))
                .Where(p => p.Own is not null && p.First is not null).ToList();
            if (pairs.Count == 0) continue;
            var same = pairs.Count(p => p.Own!.CorrectOption == p.First!.CorrectOption);
            if (same < pairs.Count) notes.Add($"{letter} kitapçığında {pairs.Count} sorunun {pairs.Count - same} tanesinde doğru şık A kitapçığından farklı");
            cancelMismatch |= pairs.Any(p => p.Own!.IsCancelled != p.First!.IsCancelled);
        }
        var message = "Soru sırası kaydedildi.";
        if (notes.Count > 0) message += $" {string.Join("; ", notes)}. Şıkların yeri de değiştirildiyse bu normaldir; değiştirilmediyse numaraları kontrol edin.";
        if (cancelMismatch) message += " İptal edilen sorular kitapçıklar arasında uyuşmuyor; \"Anahtarı düzelt\" sayfasını açıp yeniden kaydedin.";
        return notes.Count > 0 || cancelMismatch ? OperationResult.Warn(message) : OperationResult.Ok(message);
    }

    /// <summary>Puanlanmış kâğıtları günceller; kimlik ve mükerrerlik yeniden denetlenmez (kâğıdın kendisi değişmedi).</summary>
    private async Task<(int Count, int Changed, double Before, double After)> RescoreAsync(Exam exam)
    {
        var papers = await db.StudentExamPapers.Include(p => p.Answers).Include(p => p.Result)
            .Where(p => p.ExamId == exam.Id && p.Result != null).AsSplitQuery().ToListAsync();
        if (papers.Count == 0) return default;

        var keys = new Dictionary<char, IReadOnlyList<QuestionKey>>();
        foreach (var letter in Booklets.Letters(exam.BookletCount)) keys[letter] = await QuestionKeysAsync(exam.Id, letter);

        var before = papers.Average(p => p.Result!.Score);
        var changed = 0;
        foreach (var paper in papers)
        {
            var marks = AnswerSheetParser.Parse(paper.RawAnswers, exam.OptionCount).Marks;
            var score = ScoringEngine.Evaluate(keys[paper.Booklet ?? Booklets.First], marks, exam.ScoringMethod, exam.CancelRule);
            var answers = paper.Answers.ToDictionary(a => a.QuestionNumber);
            foreach (var q in score.Questions)
                (answers[q.Number].CorrectOption, answers[q.Number].Evaluation) = (q.Correct, q.Evaluation);

            var result = paper.Result!;
            if (result.Score != score.Score) changed++;
            (result.CorrectCount, result.WrongCount, result.BlankCount, result.Net, result.Score) =
                (score.Correct, score.Wrong, score.Blank, score.Net, score.Score);
        }
        await db.SaveChangesAsync();
        return (papers.Count, changed, Math.Round(before, 2), Math.Round(papers.Average(p => p.Result!.Score), 2));
    }

    private async Task<int> RecheckQueueAsync(Exam exam)
    {
        var released = 0;
        var queue = await db.StudentExamPapers.Where(p => p.ExamId == exam.Id && p.Status == PaperStatus.KontrolGerekli).OrderBy(p => p.Id).ToListAsync();
        foreach (var paper in queue)
        {
            await EvaluatePaperAsync(exam, paper, AnswerSheetParser.Parse(paper.RawAnswers, exam.OptionCount), reviewed: paper.ReviewedAt is not null);
            if (paper.Status != PaperStatus.KontrolGerekli) released++;
            await db.SaveChangesAsync();
        }
        return released;
    }

    private Task<List<QuestionKey>> QuestionKeysAsync(int examId, char booklet) =>
        db.ExamQuestions.Where(q => q.ExamId == examId && q.Booklet == booklet).OrderBy(q => q.Number)
            .Select(q => new QuestionKey(q.Number, q.CorrectOption, q.Points, q.IsCancelled)).ToListAsync();

    /// <summary>Soru puanları. "Puanı dağıt" kuralında iptal edilen soru 0 puandır, toplam puan kalan sorulara bölünür.</summary>
    private static IReadOnlyList<double> PointsOf(double total, int count, IReadOnlySet<int> cancelled, CancelRule rule)
    {
        if (cancelled.Count == 0 || rule == CancelRule.HerkeseDogru) return ScoringEngine.DistributePoints(total, count);
        var shares = new Queue<double>(ScoringEngine.DistributePoints(total, count - cancelled.Count));
        return Enumerable.Range(1, count).Select(n => cancelled.Contains(n) ? 0 : shares.Dequeue()).ToList();
    }
}
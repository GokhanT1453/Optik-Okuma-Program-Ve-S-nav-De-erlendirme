using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;

namespace OptikSinav.BLL.Scoring;

public sealed record QuestionKey(int Number, char CorrectOption, double Points, bool Cancelled = false);

public sealed record QuestionEvaluation(int Number, char? Given, char Correct, AnswerEvaluation Evaluation);

public sealed record ScoreResult(
    IReadOnlyList<QuestionEvaluation> Questions,
    int Correct,
    int Wrong,
    int Blank,
    double Net,
    double Score);

/// <summary>
/// Öğrenci cevaplarını onaylı cevap anahtarıyla karşılaştırıp puanlar.
/// Kurallar:
/// <list type="bullet">
/// <item>Birden fazla işaretlenen soru yanlış sayılır.</item>
/// <item>Net = Doğru − Yanlış / k (k: kaç yanlışın bir doğruyu götürdüğü; 0 ise ceza yok).</item>
/// <item>Puan = doğru soruların puanı − yanlış soruların puanı / k; 0'ın altına düşmez.</item>
/// <item>Belirsiz ('?') işaret içeren kâğıt puanlanamaz; önce kontrol kuyruğunda düzeltilmelidir.</item>
/// <item>İptal edilen sorunun cevabına bakılmaz: kurala göre ya herkes için doğru sayılır ya da hiç sayılmaz
/// (puanı önceden diğer sorulara dağıtılmıştır).</item>
/// </list>
/// </summary>
public static class ScoringEngine
{
    /// <summary>Puanlamayı engelleyen belirsiz işaretler; iptal edilen sorulardakiler önemsizdir.</summary>
    public static int CountUnclear(IReadOnlyList<QuestionKey> key, IReadOnlyList<AnswerMark> answers) =>
        answers.Where((a, i) => a.Kind == MarkKind.Unclear && !(i < key.Count && key[i].Cancelled)).Count();

    public static ScoreResult Evaluate(IReadOnlyList<QuestionKey> key, IReadOnlyList<AnswerMark> answers, ScoringMethod method,
        CancelRule cancelRule = CancelRule.HerkeseDogru)
    {
        if (key.Count == 0)
            throw new ArgumentException("Cevap anahtarı boş.", nameof(key));
        if (answers.Count != key.Count)
            throw new ArgumentException($"Cevap sayısı ({answers.Count}) anahtardaki soru sayısıyla ({key.Count}) eşleşmiyor.", nameof(answers));
        if (CountUnclear(key, answers) > 0)
            throw new InvalidOperationException("Belirsiz işaret içeren kâğıt puanlanamaz; önce düzeltilmelidir.");

        var evaluations = new List<QuestionEvaluation>(key.Count);
        int correct = 0, wrong = 0, blank = 0;
        double correctPoints = 0, wrongPoints = 0;

        for (var i = 0; i < key.Count; i++)
        {
            var q = key[i];
            var a = answers[i];

            AnswerEvaluation evaluation;
            if (q.Cancelled) evaluation = AnswerEvaluation.Iptal;
            else if (a.Kind == MarkKind.Blank) evaluation = AnswerEvaluation.Bos;
            else if (a.Kind == MarkKind.Multiple) evaluation = AnswerEvaluation.CokluIsaret;
            else if (a.Option == q.CorrectOption) evaluation = AnswerEvaluation.Dogru;
            else evaluation = AnswerEvaluation.Yanlis;

            switch (evaluation)
            {
                case AnswerEvaluation.Dogru: correct++; correctPoints += q.Points; break;
                case AnswerEvaluation.Bos: blank++; break;
                case AnswerEvaluation.Iptal:
                    if (cancelRule == CancelRule.HerkeseDogru) { correct++; correctPoints += q.Points; }
                    break;
                default: wrong++; wrongPoints += q.Points; break; // Yanlış ve çoklu işaret
            }

            evaluations.Add(new QuestionEvaluation(q.Number, a.Kind == MarkKind.Option ? a.Option : null, q.CorrectOption, evaluation));
        }

        var divisor = (int)method;
        var net = divisor > 0 ? correct - (double)wrong / divisor : correct;
        var score = divisor > 0 ? correctPoints - wrongPoints / divisor : correctPoints;

        return new ScoreResult(evaluations, correct, wrong, blank,
            Math.Round(net, 2), Math.Round(Math.Max(0, score), 2));
    }

    /// <summary>Toplam puanı sorulara eşit dağıtır; yuvarlama farkı son soruya eklenir ki toplam tam tutsun.</summary>
    public static IReadOnlyList<double> DistributePoints(double totalPoints, int questionCount)
    {
        if (questionCount <= 0) throw new ArgumentOutOfRangeException(nameof(questionCount));

        var each = Math.Round(totalPoints / questionCount, 4);
        var points = Enumerable.Repeat(each, questionCount).ToArray();
        points[^1] = Math.Round(totalPoints - each * (questionCount - 1), 4);
        return points;
    }
}

using OptikSinav.Entities;
using System.ComponentModel.DataAnnotations;

namespace OptikSinav.BLL.Analysis;

public enum TopicLevel
{
    [Display(Name = "Çalışmalı")] Calismali = 0,
    [Display(Name = "Orta")] Orta = 1,
    [Display(Name = "İyi")] Iyi = 2
}

/// <summary>Bir öğrencinin (veya sınıfın) bir konudaki doğru/yanlış/boş sayıları.</summary>
public sealed record TopicScore(int TopicId, int Correct, int Wrong, int Blank)
{
    public int Questions => Correct + Wrong + Blank;

    /// <summary>Başarı yüzdesi: doğru / konudaki tüm sorular. Boş bırakılan soru başarı sayılmaz.</summary>
    public double Rate => Questions == 0 ? 0 : Math.Round(100.0 * Correct / Questions, 1);

    public TopicLevel Level => TopicAnalysis.LevelOf(Rate);
}

/// <summary>Soruların konu gruplarına göre başarı hesabı. Puanı veya sıralamayı etkilemez.</summary>
public static class TopicAnalysis
{
    public const double GoodRate = 70;
    public const double WeakRate = 40;

    /// <summary>Bundan az sorulu konuda sonuç rastlantıya çok açıktır; ekranda "az soru" uyarısı gösterilir.</summary>
    public const int FewQuestions = 3;

    public static TopicLevel LevelOf(double rate) =>
        rate >= GoodRate ? TopicLevel.Iyi : rate >= WeakRate ? TopicLevel.Orta : TopicLevel.Calismali;

    /// <summary>Konu başına sayılar. Konusu olmayan ve iptal edilen sorular hesaba katılmaz.</summary>
    /// <param name="topicOf">Soru numarası → konu.</param>
    public static IReadOnlyDictionary<int, TopicScore> Score(IReadOnlyDictionary<int, int> topicOf,
        IEnumerable<(int Question, AnswerEvaluation Evaluation)> answers)
    {
        var result = new Dictionary<int, TopicScore>();
        foreach (var (question, evaluation) in answers)
        {
            if (evaluation == AnswerEvaluation.Iptal || !topicOf.TryGetValue(question, out var topic)) continue;
            var s = result.GetValueOrDefault(topic) ?? new TopicScore(topic, 0, 0, 0);
            result[topic] = evaluation switch
            {
                AnswerEvaluation.Dogru => s with { Correct = s.Correct + 1 },
                AnswerEvaluation.Bos => s with { Blank = s.Blank + 1 },
                _ => s with { Wrong = s.Wrong + 1 } // Yanlış ve çoklu işaret
            };
        }
        return result;
    }
}

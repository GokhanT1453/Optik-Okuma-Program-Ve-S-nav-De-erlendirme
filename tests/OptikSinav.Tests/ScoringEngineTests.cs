using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;

namespace OptikSinav.Tests;

public class ScoringEngineTests
{
    private static IReadOnlyList<QuestionKey> Key(string answers, double total = 100)
    {
        var points = ScoringEngine.DistributePoints(total, answers.Length);
        return answers.Select((c, i) => new QuestionKey(i + 1, c, points[i])).ToList();
    }

    private static IReadOnlyList<AnswerMark> Marks(string raw) => AnswerSheetParser.Parse(raw, 5).Marks;

    [Fact]
    public void Counts_correct_wrong_blank_without_penalty()
    {
        // 10 soru: 6 doğru, 2 yanlış, 2 boş
        var result = ScoringEngine.Evaluate(Key("ABCDEABCDE"), Marks("ABCDEAEE--"), ScoringMethod.YanlisGoturmez);

        Assert.Equal(6, result.Correct);
        Assert.Equal(2, result.Wrong);
        Assert.Equal(2, result.Blank);
        Assert.Equal(6, result.Net);
        Assert.Equal(60, result.Score);
    }

    [Fact]
    public void Four_wrong_cancel_one_correct()
    {
        // 40 soru: 32 doğru, 8 yanlış → net 30, puan 30/40*100 = 75
        var key = new string('A', 40);
        var answers = new string('A', 32) + new string('B', 8);

        var result = ScoringEngine.Evaluate(Key(key), Marks(answers), ScoringMethod.DortYanlisBirDogru);

        Assert.Equal(30, result.Net);
        Assert.Equal(75, result.Score);
    }

    [Fact]
    public void Three_wrong_cancel_one_correct()
    {
        var result = ScoringEngine.Evaluate(Key("AAAAAA"), Marks("AAABBB"), ScoringMethod.UcYanlisBirDogru);

        Assert.Equal(2, result.Net);
        Assert.Equal(33.33, result.Score);
    }

    [Fact]
    public void Multiple_marks_count_as_wrong()
    {
        var result = ScoringEngine.Evaluate(Key("ABCD"), Marks("A*CD"), ScoringMethod.YanlisGoturmez);

        Assert.Equal(3, result.Correct);
        Assert.Equal(1, result.Wrong);
        Assert.Equal(AnswerEvaluation.CokluIsaret, result.Questions[1].Evaluation);
        Assert.Null(result.Questions[1].Given);
    }

    [Fact]
    public void Score_never_goes_below_zero()
    {
        var result = ScoringEngine.Evaluate(Key("AAAA"), Marks("BBBB"), ScoringMethod.UcYanlisBirDogru);

        Assert.True(result.Net < 0);
        Assert.Equal(0, result.Score);
    }

    [Fact]
    public void Unclear_marks_cannot_be_scored()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ScoringEngine.Evaluate(Key("ABCD"), Marks("AB?D"), ScoringMethod.YanlisGoturmez));
    }

    [Fact]
    public void Answer_count_must_match_key()
    {
        Assert.Throws<ArgumentException>(() =>
            ScoringEngine.Evaluate(Key("ABCD"), Marks("ABC"), ScoringMethod.YanlisGoturmez));
    }

    [Theory]
    [InlineData(100, 3)]
    [InlineData(100, 7)]
    [InlineData(40, 40)]
    public void Distributed_points_sum_to_total(double total, int count)
    {
        var points = ScoringEngine.DistributePoints(total, count);

        Assert.Equal(count, points.Count);
        Assert.Equal(total, Math.Round(points.Sum(), 6));
    }
}

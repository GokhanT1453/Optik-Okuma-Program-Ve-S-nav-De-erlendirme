using OptikSinav.Entities;
using OptikSinav.BLL.Analysis;
using OptikSinav.BLL;

namespace OptikSinav.Tests;

public class TopicTests
{
    private static string Parse(string text) => string.Join(" | ",
        TopicListParser.Parse(TopicListParser.SplitText(text)).Select(t => $"{t.Name}[{TopicService.FormatQuestions(t.Questions)}]"));

    [Theory]
    [InlineData("Limit ve Süreklilik\r\nTürev\r\n\r\nİntegral", "Limit ve Süreklilik[] | Türev[] | İntegral[]")]
    [InlineData("1. Limit\n2) Türev\n3 - İntegral", "Limit[] | Türev[] | İntegral[]")]
    [InlineData("• Limit\n- Türev", "Limit[] | Türev[]")]
    [InlineData("2. Dünya Savaşı\nSoğuk Savaş", "2. Dünya Savaşı[] | Soğuk Savaş[]")]
    [InlineData("1. Hafta: Limit\n2. Hafta: Türev", "1. Hafta: Limit[] | 2. Hafta: Türev[]")]
    [InlineData("Türev: 1-10, 15\n11-14: İntegral", "Türev[1-10, 15] | İntegral[11-14]")]
    [InlineData("Soru\tKonu\n1\tLimit\n2\tLimit\n3\tTürev", "Limit[1-2] | Türev[3]")]
    [InlineData("Hafta;Konu\n1;Limit\n2;Türev", "Limit[] | Türev[]")]
    [InlineData("1-5;Limit\n6-10;türev\n11;TÜREV", "Limit[1-5] | türev[6-11]")]
    [InlineData("10-6: Limit", "Limit[6-10]")]
    [InlineData("  \n\n", "")]
    public void Topic_lists_are_understood(string text, string expected) => Assert.Equal(expected, Parse(text));

    [Fact]
    public void Success_is_counted_per_topic()
    {
        var topicOf = new Dictionary<int, int> { [1] = 10, [2] = 10, [3] = 10, [4] = 20 };
        var scores = TopicAnalysis.Score(topicOf,
        [
            (1, AnswerEvaluation.Dogru), (2, AnswerEvaluation.Dogru), (3, AnswerEvaluation.Bos),
            (4, AnswerEvaluation.CokluIsaret), (5, AnswerEvaluation.Dogru) // 5. sorunun konusu yok
        ]);

        Assert.Equal(2, scores.Count);
        Assert.Equal((2, 0, 1), (scores[10].Correct, scores[10].Wrong, scores[10].Blank));
        Assert.Equal(66.7, scores[10].Rate);
        Assert.Equal(TopicLevel.Orta, scores[10].Level);
        Assert.Equal((1, TopicLevel.Calismali), (scores[20].Wrong, scores[20].Level));
    }

    [Theory]
    [InlineData(70, TopicLevel.Iyi)]
    [InlineData(69.9, TopicLevel.Orta)]
    [InlineData(40, TopicLevel.Orta)]
    [InlineData(39.9, TopicLevel.Calismali)]
    public void Level_limits(double rate, TopicLevel expected) => Assert.Equal(expected, TopicAnalysis.LevelOf(rate));

    [Fact]
    public void Broken_assignment_text_is_ignored() =>
        Assert.Equal(new Dictionary<int, int> { [1] = 5, [3] = 7 }, TopicService.ParseAssignments("1:5,x:2,3:7,,4,5:"));
}

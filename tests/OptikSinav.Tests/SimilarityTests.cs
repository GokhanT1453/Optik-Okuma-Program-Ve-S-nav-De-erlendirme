using OptikSinav.BLL.Analysis;

namespace OptikSinav.Tests;

public class SimilarityTests
{
    /// <summary>
    /// Yapay sınıf: öğrencilerin düzeyi, soruların zorluğu ve çeldiricilerin çekiciliği değişir; herkes bağımsız cevaplar.
    /// </summary>
    internal static (string Key, List<string> Papers) HonestClass(int seed, int students, int questions, double level = 0.3)
    {
        var r = new Random(seed);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        var key = Enumerable.Range(0, questions).Select(_ => r.Next(5)).ToArray();
        var difficulty = Enumerable.Range(0, questions).Select(_ => Gauss()).ToArray();
        var appeal = Enumerable.Range(0, questions).Select(i =>
            Enumerable.Range(0, 5).Select(o => o == key[i] ? 0 : Math.Exp(Gauss())).ToArray()).ToArray();

        var papers = new List<string>();
        for (var s = 0; s < students; s++)
        {
            var ability = level + Gauss();
            papers.Add(string.Concat(Enumerable.Range(0, questions).Select(i =>
            {
                if (r.NextDouble() < 1 / (1 + Math.Exp(difficulty[i] - ability))) return (char)('A' + key[i]);
                if (r.NextDouble() < 0.1) return '-';
                var pick = r.NextDouble() * appeal[i].Sum();
                var option = Enumerable.Range(0, 5).Where(o => o != key[i]).First(o => (pick -= appeal[i][o]) <= 0 || o == (key[i] == 4 ? 3 : 4));
                return (char)('A' + option);
            })));
        }
        return (string.Concat(key.Select(k => (char)('A' + k))), papers);
    }

    private static IReadOnlyList<PairSimilarity> Analyze(string key, IEnumerable<string> papers) =>
        SimilarityAnalysis.Analyze(key, papers.Select((p, i) => new PaperAnswers(i, p)).ToList(), 5);

    [Fact]
    public void Honest_classes_are_rarely_flagged()
    {
        // 200 dürüst sınıf: "yüksek" en fazla %2'sinde, "incelenmeli" en fazla %8'inde çıkmalı.
        int high = 0, review = 0;
        for (var seed = 0; seed < 200; seed++)
        {
            var (key, papers) = HonestClass(seed, 25, 40);
            var pairs = Analyze(key, papers);
            Assert.Equal(300, pairs.Count);
            if (pairs.Any(p => p.Level == SimilarityLevel.Yuksek)) high++;
            if (pairs.Any(p => p.Level != SimilarityLevel.Olagan)) review++;
        }
        Assert.InRange(high, 0, 4);
        Assert.InRange(review, 0, 16);
    }

    [Fact]
    public void Copied_paper_is_found_and_ranked_first()
    {
        var found = 0;
        for (var seed = 0; seed < 50; seed++)
        {
            var (key, papers) = HonestClass(seed, 25, 40, level: 0);
            papers[7] = papers[3][..30] + papers[7][30..]; // 40 sorunun ilk 30'u kopya
            var top = Analyze(key, papers)[0];
            if ((top.PaperA, top.PaperB, top.Level) == (3, 7, SimilarityLevel.Yuksek)) found++;
        }
        Assert.InRange(found, 45, 50);
    }

    [Fact]
    public void Same_correct_answers_are_not_suspicious()
    {
        var (key, papers) = HonestClass(1, 25, 40);
        papers[0] = key;
        papers[1] = key;
        papers[2] = "-" + key[1..];
        var pair = Analyze(key, papers).Single(p => p.PaperA == 0 && p.PaperB == 1);
        Assert.Equal(40, pair.Same);
        Assert.Equal(0, pair.SameWrong);
        Assert.Equal(SimilarityLevel.Olagan, pair.Level);
    }

    [Fact]
    public void Counts_ignore_blank_multiple_and_unclear_marks()
    {
        const string key = "AAAAAAAAAA";
        var pair = Analyze(key, ["ABBC-*?AAB", "ABDC-*?ABB"]).Single();
        Assert.Equal(7, pair.Compared);
        Assert.Equal(5, pair.Same);      // 1, 2, 4, 8 ve 10. sorular
        Assert.Equal(4, pair.BothWrong); // 2, 3, 4 ve 10. sorular
        Assert.Equal(3, pair.SameWrong); // 2, 4 ve 10. sorular
        Assert.Equal(SimilarityLevel.Olagan, pair.Level); // 8'den az ortak cevap: değerlendirilmez
    }

    [Fact]
    public void Similar_pairs_are_grouped()
    {
        PairSimilarity Pair(int a, int b) => new(a, b, 40, 40, 10, 10, 10, 0, 0, SimilarityLevel.Yuksek);
        var groups = SimilarityAnalysis.Groups([Pair(1, 2), Pair(5, 6), Pair(2, 3)]);
        Assert.Equal([[1, 2, 3], [5, 6]], groups.Select(g => g.ToArray()).ToArray());
    }

    [Fact]
    public void Too_few_papers_give_no_pairs()
    {
        Assert.Empty(Analyze("ABC", ["ABC"]));
        Assert.Empty(Analyze("", ["", ""]));
    }
}

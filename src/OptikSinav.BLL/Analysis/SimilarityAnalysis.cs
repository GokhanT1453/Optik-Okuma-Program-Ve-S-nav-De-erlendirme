using OptikSinav.Entities;
namespace OptikSinav.BLL.Analysis;

/// <summary>Karşılaştırılacak kâğıt. Marks: soru başına bir karakter (A-E seçenek; diğerleri karşılaştırılmaz).</summary>
public sealed record PaperAnswers(int PaperId, string Marks);

public enum SimilarityLevel
{
    /// <summary>Benzerlik tesadüfle açıklanabilir.</summary>
    Olagan = 0,
    /// <summary>Alışılmadık benzerlik; öğretim elemanı kâğıtları yan yana incelemeli.</summary>
    Incelenmeli = 1,
    /// <summary>Tesadüfle açıklanması çok zor benzerlik.</summary>
    Yuksek = 2
}

/// <summary>İki kâğıdın karşılaştırması.</summary>
/// <param name="Compared">İki öğrencinin de tek şık işaretlediği soru sayısı.</param>
/// <param name="Same">Bunlardan aynı şık işaretlenenler.</param>
/// <param name="ExpectedSame">İki öğrenci birbirinden bağımsız çalışsaydı beklenen aynı cevap sayısı.</param>
/// <param name="BothWrong">İkisinin de yanlış yaptığı sorular.</param>
/// <param name="SameWrong">İkisinin de aynı yanlış şıkkı işaretlediği sorular (en güçlü belirti).</param>
/// <param name="PValue">Bu kadar benzerliğin (veya fazlasının) bağımsız çalışan iki öğrencide görülme olasılığı.</param>
/// <param name="FalseAlarms">Sınıfın tümünde yalnızca tesadüfen bu kadar benzer çıkması beklenen çift sayısı.</param>
public sealed record PairSimilarity(
    int PaperA, int PaperB, int Compared, int Same, double ExpectedSame,
    int BothWrong, int SameWrong, double PValue, double FalseAlarms, SimilarityLevel Level);

/// <summary>
/// Cevap benzerliği analizi. Her kâğıt çifti için "bu iki öğrenci birbirinden bağımsız çalışsaydı cevapları
/// bu kadar benzer miydi?" sorusunu yanıtlar.
/// <list type="number">
/// <item>Öğrencilerin düzeyi ve soruların zorluğu birlikte kestirilir (Rasch modeli). Böylece iki başarılı öğrencinin
/// aynı DOĞRU cevapları şüphe doğurmaz.</item>
/// <item>Her yanlış şıkkın sınıfta ne kadar çekici olduğu hesaplanır. Herkesin düştüğü çeldiricide buluşmak zayıf,
/// kimsenin seçmediği şıkta buluşmak güçlü belirtidir.</item>
/// <item>Aynı cevapların ağırlıklı toplamı alınır ve bağımsızlık altında bu toplama ulaşma olasılığı hesaplanır.</item>
/// <item>Olasılık, karşılaştırılan çift sayısıyla düzeltilir; kalabalık sınıfta tesadüfi eşleşmeler elenir.</item>
/// </list>
/// Sonuç KANIT DEĞİLDİR; hangi kâğıtların elle inceleneceğini gösterir.
/// </summary>
public static class SimilarityAnalysis
{
    /// <summary>Bundan az ortak cevaplı sorusu olan çiftler değerlendirilmez.</summary>
    public const int MinCompared = 8;

    /// <summary>"Yüksek" için: sınıfın tümünde tesadüfen beklenen çift sayısı en fazla bu kadar olmalı.</summary>
    public const double HighFalseAlarms = 0.001;
    public const double ReviewFalseAlarms = 0.02;

    /// <summary>Ortak yanlışı az olan çift, olasılığı ne olursa olsun işaretlenmez: doğru cevapta buluşmak belirti sayılmaz.</summary>
    public const int MinSameWrongHigh = 4;
    public const int MinSameWrongReview = 3;

    private const double Prior = 1 / (1.5 * 1.5); // düzey ve zorluk kestirimini uç değerlerden korur
    private const double Pseudo = 2;              // az gözlemli çeldiricide dağılımı eşitliğe yaklaştırır
    private const double Bin = 0.1;

    /// <summary>Bütün çiftleri karşılaştırır; en şüphelisi başta olacak şekilde döner.</summary>
    /// <param name="totalPairs">Sınıf kitapçıklara ayrılmışsa bütün gruplardaki çift sayısı; "tesadüfen beklenen çift" ona göre hesaplanır.</param>
    public static IReadOnlyList<PairSimilarity> Analyze(string key, IReadOnlyList<PaperAnswers> papers, int optionCount, int? totalPairs = null)
    {
        int n = papers.Count, m = key.Length;
        if (n < 2 || m == 0) return [];

        var x = new int[n][];
        for (var s = 0; s < n; s++)
        {
            x[s] = new int[m];
            for (var i = 0; i < m; i++)
            {
                var o = i < papers[s].Marks.Length ? papers[s].Marks[i] - 'A' : -1;
                x[s][i] = o >= 0 && o < optionCount ? o : -1;
            }
        }
        var k = key.Select(c => c - 'A').ToArray();

        var p = FitCorrectProbability(x, k);
        var counts = new int[m, optionCount]; // yanlış şıkların seçilme sayısı
        var wrong = new int[m];
        for (var s = 0; s < n; s++)
            for (var i = 0; i < m; i++)
                if (x[s][i] >= 0 && x[s][i] != k[i]) { counts[i, x[s][i]]++; wrong[i]++; }

        var pairCount = Math.Max(totalPairs ?? 0, n * (n - 1) / 2);
        var rows = new PairSimilarity[n][];
        Parallel.For(0, n, a =>
        {
            var row = new PairSimilarity[n - a - 1];
            for (var b = a + 1; b < n; b++)
                row[b - a - 1] = Compare(papers[a].PaperId, papers[b].PaperId, x[a], x[b], p[a], p[b], k, counts, wrong, optionCount, pairCount);
            rows[a] = row;
        });

        return rows.SelectMany(r => r)
            .OrderByDescending(r => r.Level).ThenBy(r => r.PValue).ThenByDescending(r => r.SameWrong).ThenByDescending(r => r.Same)
            .ToList();
    }

    /// <summary>Birbirine benzeyen kâğıtları gruplar (A-B ve B-C işaretliyse A, B, C aynı gruptadır).</summary>
    public static IReadOnlyList<IReadOnlyList<int>> Groups(IEnumerable<PairSimilarity> flagged)
    {
        var parent = new Dictionary<int, int>();
        int Find(int v)
        {
            parent.TryAdd(v, v);
            while (parent[v] != v) v = parent[v];
            return v;
        }
        foreach (var pair in flagged)
        {
            int a = Find(pair.PaperA), b = Find(pair.PaperB);
            if (a != b) parent[b] = a;
        }
        return parent.Keys.ToList().GroupBy(Find).Select(g => (IReadOnlyList<int>)g.Order().ToList())
            .OrderByDescending(g => g.Count).ToList();
    }

    private static PairSimilarity Compare(int idA, int idB, int[] xa, int[] xb, double[] pa, double[] pb, int[] key,
        int[,] counts, int[] wrong, int options, int pairCount)
    {
        var m = key.Length;
        int compared = 0, same = 0, bothWrong = 0, sameWrong = 0, observed = 0;
        double expected = 0, mean = 0, variance = 0;
        var items = new List<(double Prob, int Gain)[]>(m);

        for (var i = 0; i < m; i++)
        {
            int oa = xa[i], ob = xb[i];
            if (oa < 0 || ob < 0) continue;
            compared++;
            if (oa == ob) same++;
            if (oa != key[i] && ob != key[i])
            {
                bothWrong++;
                if (oa == ob) sameWrong++;
            }

            // Çeldirici dağılımı incelenen iki kâğıt HARİÇ hesaplanır; yoksa kopya kendi izini örterdi.
            var others = wrong[i] - (oa != key[i] ? 1 : 0) - (ob != key[i] ? 1 : 0);
            var outcomes = new (double Prob, int Gain)[options];
            double itemMean = 0, itemSquare = 0;
            for (var o = 0; o < options; o++)
            {
                double qa, qb;
                if (o == key[i]) { qa = pa[i]; qb = pb[i]; }
                else
                {
                    var c = counts[i, o] - (oa == o ? 1 : 0) - (ob == o ? 1 : 0);
                    var share = (c + Pseudo / (options - 1)) / (others + Pseudo);
                    qa = (1 - pa[i]) * share;
                    qb = (1 - pb[i]) * share;
                }
                // Ağırlık: beklenmedik cevapta buluşmak, beklenen cevapta buluşmaktan daha çok şey söyler.
                var gain = Math.Max(1, (int)Math.Round(Math.Log(1 + 1 / Math.Max(qa, qb)) / Bin));
                var prob = qa * qb;
                outcomes[o] = (prob, gain);
                expected += prob;
                itemMean += prob * gain;
                itemSquare += prob * gain * gain;
                if (oa == o && ob == o) observed += gain;
            }
            mean += itemMean;
            variance += itemSquare - itemMean * itemMean;
            items.Add(outcomes);
        }

        // Ortalamanın üstünde belirgin bir benzerlik yoksa kesin hesaba gerek yok.
        var pValue = 1.0;
        if (compared >= MinCompared && sameWrong > 0 && observed > mean + 1.5 * Math.Sqrt(variance))
            pValue = TailProbability(items, observed);

        var falseAlarms = pValue * pairCount;
        var level = falseAlarms <= HighFalseAlarms && sameWrong >= MinSameWrongHigh ? SimilarityLevel.Yuksek
            : falseAlarms <= ReviewFalseAlarms && sameWrong >= MinSameWrongReview ? SimilarityLevel.Incelenmeli
            : SimilarityLevel.Olagan;
        return new PairSimilarity(idA, idB, compared, same, expected, bothWrong, sameWrong, pValue, falseAlarms, level);
    }

    /// <summary>P(toplam ≥ gözlenen): soruların bağımsız katkılarının dağılımı evrişimle tam olarak hesaplanır.</summary>
    private static double TailProbability(List<(double Prob, int Gain)[]> items, int observed)
    {
        // dist[observed] = "gözlenene ulaşan veya geçen" toplam olasılık.
        var dist = new double[observed + 1];
        var next = new double[observed + 1];
        dist[0] = 1;
        var top = 0;
        foreach (var outcomes in items)
        {
            Array.Clear(next, 0, observed + 1);
            var stay = 1 - outcomes.Sum(o => o.Prob);
            var newTop = top;
            for (var v = 0; v <= top; v++)
            {
                var d = dist[v];
                if (d == 0) continue;
                next[v] += v == observed ? d : d * stay;
                if (v == observed) continue;
                foreach (var (prob, gain) in outcomes)
                {
                    var t = Math.Min(observed, v + gain);
                    next[t] += d * prob;
                    if (t > newTop) newTop = t;
                }
            }
            (dist, next) = (next, dist);
            top = newTop;
        }
        return Math.Min(1, dist[observed]);
    }

    /// <summary>Öğrenci düzeyi − soru zorluğu modeli (Rasch): cevaplanan soruda doğru yapma olasılığı.</summary>
    private static double[][] FitCorrectProbability(int[][] x, int[] key)
    {
        int n = x.Length, m = key.Length;
        var ability = new double[n];
        var ease = new double[m];

        // Genel başarı düzeyi başlangıç noktasıdır; öğrenci ve soru etkileri ondan sapmadır.
        int answered = 0, right = 0;
        for (var s = 0; s < n; s++)
            for (var i = 0; i < m; i++)
                if (x[s][i] >= 0) { answered++; if (x[s][i] == key[i]) right++; }
        var overall = Math.Log((right + 1.0) / (answered - right + 1.0));

        for (var round = 0; round < 25; round++)
        {
            for (var s = 0; s < n; s++)
            {
                double g = -Prior * ability[s], h = Prior;
                for (var i = 0; i < m; i++)
                {
                    if (x[s][i] < 0) continue;
                    var q = Sigmoid(overall + ability[s] + ease[i]);
                    g += (x[s][i] == key[i] ? 1 : 0) - q;
                    h += q * (1 - q);
                }
                ability[s] += Math.Clamp(g / h, -1, 1);
            }
            for (var i = 0; i < m; i++)
            {
                double g = -Prior * ease[i], h = Prior;
                for (var s = 0; s < n; s++)
                {
                    if (x[s][i] < 0) continue;
                    var q = Sigmoid(overall + ability[s] + ease[i]);
                    g += (x[s][i] == key[i] ? 1 : 0) - q;
                    h += q * (1 - q);
                }
                ease[i] += Math.Clamp(g / h, -1, 1);
            }
        }

        var p = new double[n][];
        for (var s = 0; s < n; s++)
        {
            p[s] = new double[m];
            for (var i = 0; i < m; i++) p[s][i] = Math.Clamp(Sigmoid(overall + ability[s] + ease[i]), 0.02, 0.98);
        }
        return p;
    }

    private static double Sigmoid(double v) => 1 / (1 + Math.Exp(-v));
}

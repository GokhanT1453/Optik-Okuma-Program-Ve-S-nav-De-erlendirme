namespace OptikSinav.Omr.Templates;

/// <summary>Şablon koordinatını görüntü pikseline çeviren eşleme.</summary>
internal delegate (double X, double Y) Mapper(double x, double y);

/// <summary>
/// Yuvarlak ölçümleri. "Halka puanı": basılı yuvarlağın çerçevesi (halka) içinden ve dışından koyudur — yuvarlağın
/// gerçekten orada olduğunu gösterir; hizalama ve oturtma bunu en büyükleyerek yapılır.
/// "Doluluk": yuvarlağın iç bölgesindeki (yarıçapın %60'ı) mürekkep oranı — kalem işaretini ölçer.
/// </summary>
internal static class TemplateScoring
{
    private static readonly (double X, double Y)[] Ring = Circle(16, 1.0);
    private static readonly (double X, double Y)[] Inner = Circle(8, 0.45);
    private static readonly (double X, double Y)[] Outer = Circle(16, 1.5);
    private static readonly (double X, double Y)[] Box = BoxRing(5);
    // Sık dizilmiş formlarda yarıçapın 1,5 katı komşu yuvarlağın çerçevesine denk gelir; oturtmada aradaki boşluğa bakılır.
    private static readonly (double X, double Y)[] NearOuter = Circle(16, 1.28);
    private static readonly (double X, double Y)[] NearBox = BoxRing(5).Select(p => (p.X * 1.28, p.Y * 1.28)).ToArray();
    private static readonly (double X, double Y)[] FillPoints = BuildFillPoints();

    public static double RingScore(GrayImage luma, Mapper map, double cx, double cy, double rx, double ry)
    {
        double Mean((double X, double Y)[] pts)
        {
            double sum = 0;
            foreach (var (ox, oy) in pts)
            {
                var (x, y) = map(cx + ox * rx, cy + oy * ry);
                sum += 255 - luma.SampleBilinear(x, y);
            }
            return sum / pts.Length;
        }
        return Mean(Ring) - 0.5 * (Mean(Inner) + Mean(Outer));
    }

    /// <summary>
    /// Oturtma puanı: basılı çerçeve her yönde koyu olmalı. Halka ortalaması yerine en açık yarısının ortalaması alınır;
    /// böylece harfler, soru numaraları ve komşu yuvarlakların arası (halkayı yalnızca birkaç noktada keser) puan almaz.
    /// </summary>
    public static double FitScore(GrayImage luma, double cx, double cy, double rx, double ry, bool box)
    {
        var ring = box ? Box : Ring;
        Span<double> v = stackalloc double[ring.Length];
        for (var i = 0; i < ring.Length; i++) v[i] = 255 - luma.SampleBilinear(cx + ring[i].X * rx, cy + ring[i].Y * ry);
        v.Sort();
        double low = 0;
        var half = v.Length / 2;
        for (var i = 0; i < half; i++) low += v[i];

        double inner = 0, outer = 0;
        foreach (var (ox, oy) in Inner) inner += 255 - luma.SampleBilinear(cx + ox * rx, cy + oy * ry);
        var near = box ? NearBox : NearOuter;
        foreach (var (ox, oy) in near) outer += 255 - luma.SampleBilinear(cx + ox * rx, cy + oy * ry);
        return low / half - 0.5 * (inner / Inner.Length + outer / near.Length);
    }

    public static double FillFraction(bool[] dark, int width, int height, Mapper map, double cx, double cy, double rx, double ry)
    {
        int hits = 0, total = 0;
        foreach (var (ox, oy) in FillPoints)
        {
            var (x, y) = map(cx + ox * rx, cy + oy * ry);
            int px = (int)Math.Round(x), py = (int)Math.Round(y);
            if (px < 0 || py < 0 || px >= width || py >= height) continue;
            total++;
            if (dark[py * width + px]) hits++;
        }
        return total == 0 ? 0 : (double)hits / total;
    }

    /// <summary>Yuvarlağın içinin, hemen dışındaki kâğıda göre ortalama koyuluğu (0 = kâğıt, 1 = siyah).</summary>
    public static double Darkness(GrayImage img, Mapper map, double cx, double cy, double rx, double ry)
    {
        double inside = 0;
        foreach (var (ox, oy) in FillPoints)
        {
            var (x, y) = map(cx + ox * rx, cy + oy * ry);
            inside += img.SampleBilinear(x, y);
        }
        Span<double> outside = stackalloc double[NearOuter.Length];
        for (var i = 0; i < NearOuter.Length; i++)
        {
            var (x, y) = map(cx + NearOuter[i].X * rx, cy + NearOuter[i].Y * ry);
            outside[i] = img.SampleBilinear(x, y);
        }
        outside.Sort();
        var paper = Math.Max(1, outside[outside.Length * 3 / 4]); // komşu çerçeveye değen noktalar ortalamayı bozmasın
        return Math.Clamp(1 - inside / FillPoints.Length / paper, 0, 1);
    }

    /// <summary>Halka üzerindeki ve dışındaki örnek noktaları (baskı rengi tespiti için).</summary>
    public static IEnumerable<(double X, double Y, bool OnRing)> RingAndOuter(double cx, double cy, double rx, double ry)
    {
        foreach (var (ox, oy) in Ring) yield return (cx + ox * rx, cy + oy * ry, true);
        foreach (var (ox, oy) in Outer) yield return (cx + ox * rx, cy + oy * ry, false);
    }

    private static (double, double)[] Circle(int n, double r) =>
        Enumerable.Range(0, n).Select(i => (r * Math.Cos(2 * Math.PI * i / n), r * Math.Sin(2 * Math.PI * i / n))).ToArray();

    /// <summary>Dikdörtgen kutucuk çerçevesi: her kenarda <paramref name="n"/> aralık.</summary>
    private static (double X, double Y)[] BoxRing(int n) =>
        Enumerable.Range(0, n).SelectMany(i =>
        {
            var a = -1 + 2.0 * i / n;
            return new (double X, double Y)[] { (a, -1), (1, a), (-a, 1), (-1, -a) };
        }).ToArray();

    private static (double, double)[] BuildFillPoints()
    {
        var list = new List<(double, double)>();
        for (var i = -4; i <= 4; i++)
            for (var j = -4; j <= 4; j++)
                if (i * i + j * j <= 16)
                    list.Add((i / 4.0 * 0.6, j / 4.0 * 0.6));
        return list.ToArray();
    }
}

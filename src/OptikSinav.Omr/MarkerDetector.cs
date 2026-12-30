namespace OptikSinav.Omr;

/// <summary>
/// Formun dört köşesindeki dolu kare hizalama işaretlerini bulur.
/// 1) Koyu pikseller bağlı bileşenlere ayrılır.
/// 2) Kare benzeri (en-boy ≈ 1) ve dolu (doluluk ≥ %60) bileşenler aday seçilir; görüntü kenarına değenler
///    (masa, arka plan) elenir.
/// 3) En büyük adaylardan, birbirine benzer boyutlu ve dışbükey dörtgen oluşturan, alanı en büyük dörtlü seçilir.
/// </summary>
internal static class MarkerDetector
{
    private sealed record Blob(double Cx, double Cy, int Area, int MinX, int MinY, int MaxX, int MaxY);

    /// <summary>Köşe işaretlerinin merkezlerini ve piksel alanlarını döner (sol üst, sağ üst, sağ alt, sol alt).</summary>
    public static (double X, double Y, int Area)[] Find(bool[] dark, int width, int height)
    {
        var minDim = Math.Min(width, height);
        var maxDim = Math.Max(width, height);
        var minSide = Math.Max(4, (int)(minDim * 0.008));
        var maxSide = (int)(maxDim * 0.09);

        var candidates = Components(dark, width, height, minSide * minSide / 2)
            .Where(b =>
            {
                int w = b.MaxX - b.MinX + 1, h = b.MaxY - b.MinY + 1;
                if (w < minSide || h < minSide || w > maxSide || h > maxSide) return false;
                var aspect = (double)w / h;
                if (aspect < 0.6 || aspect > 1.67) return false;
                if ((double)b.Area / (w * h) < 0.6) return false;
                return b.MinX > 0 && b.MinY > 0 && b.MaxX < width - 1 && b.MaxY < height - 1;
            })
            .OrderByDescending(b => b.Area)
            .Take(10)
            .ToList();

        if (candidates.Count < 4)
            throw new OmrException("Formun köşe işaretleri bulunamadı. Kâğıdın tamamı ve dört köşedeki siyah kareler görünecek şekilde yeniden çekin.");

        (double X, double Y, int Area)[]? best = null;
        double bestArea = 0;

        foreach (var combo in Combinations(candidates.Count, 4))
        {
            var blobs = combo.Select(i => candidates[i]).ToArray();
            var areas = blobs.Select(b => b.Area).ToArray();
            if (areas.Min() < areas.Max() * 0.25) continue; // köşe işaretleri benzer boyutta olmalı

            var cx = blobs.Average(b => b.Cx);
            var cy = blobs.Average(b => b.Cy);
            // Ekran koordinatlarında (y aşağı) açıya göre sıralama = saat yönü
            var ordered = blobs.OrderBy(b => Math.Atan2(b.Cy - cy, b.Cx - cx)).Select(b => (b.Cx, b.Cy, b.Area)).ToArray();
            var points = ordered.Select(p => (p.Cx, p.Cy)).ToArray();

            if (!IsConvex(points)) continue;
            var area = PolygonArea(points);
            if (area <= bestArea) continue;

            // Kenar oranları makul olmalı (aşırı perspektif veya rastgele lekeler elenir)
            double s0 = Dist(points[0], points[1]), s1 = Dist(points[1], points[2]);
            double s2 = Dist(points[2], points[3]), s3 = Dist(points[3], points[0]);
            if (Ratio(s0, s2) > 2 || Ratio(s1, s3) > 2) continue;
            var aspect = (s0 + s2) / (s1 + s3);
            if (aspect < 0.35 || aspect > 2.9) continue;

            bestArea = area;
            best = ordered;
        }

        if (best is null)
            throw new OmrException("Köşe işaretleri geçerli bir form dörtgeni oluşturmuyor. Kâğıdı düz bir zemine koyup tekrar çekin.");

        // Sol üstten (x+y en küçük) başlayarak saat yönünde: sol üst, sağ üst, sağ alt, sol alt
        var start = Array.IndexOf(best, best.MinBy(p => p.X + p.Y));
        return Enumerable.Range(0, 4).Select(i => best[(start + i) % 4]).ToArray();
    }

    private static List<Blob> Components(bool[] dark, int width, int height, int minArea)
    {
        var labels = new bool[dark.Length];
        var blobs = new List<Blob>();
        var stack = new Stack<int>();

        for (var start = 0; start < dark.Length; start++)
        {
            if (!dark[start] || labels[start]) continue;

            labels[start] = true;
            stack.Push(start);
            int area = 0, minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0;
            long sumX = 0, sumY = 0;

            while (stack.Count > 0)
            {
                var idx = stack.Pop();
                int x = idx % width, y = idx / width;
                area++; sumX += x; sumY += y;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;

                if (x > 0 && dark[idx - 1] && !labels[idx - 1]) { labels[idx - 1] = true; stack.Push(idx - 1); }
                if (x < width - 1 && dark[idx + 1] && !labels[idx + 1]) { labels[idx + 1] = true; stack.Push(idx + 1); }
                if (y > 0 && dark[idx - width] && !labels[idx - width]) { labels[idx - width] = true; stack.Push(idx - width); }
                if (y < height - 1 && dark[idx + width] && !labels[idx + width]) { labels[idx + width] = true; stack.Push(idx + width); }
            }

            if (area >= minArea)
                blobs.Add(new Blob((double)sumX / area, (double)sumY / area, area, minX, minY, maxX, maxY));
        }
        return blobs;
    }

    private static IEnumerable<int[]> Combinations(int n, int k)
    {
        var idx = Enumerable.Range(0, k).ToArray();
        while (true)
        {
            yield return (int[])idx.Clone();
            var i = k - 1;
            while (i >= 0 && idx[i] == n - k + i) i--;
            if (i < 0) yield break;
            idx[i]++;
            for (var j = i + 1; j < k; j++) idx[j] = idx[j - 1] + 1;
        }
    }

    private static bool IsConvex((double X, double Y)[] p)
    {
        var sign = 0;
        for (var i = 0; i < p.Length; i++)
        {
            var a = p[i];
            var b = p[(i + 1) % p.Length];
            var c = p[(i + 2) % p.Length];
            var cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            var s = Math.Sign(cross);
            if (s == 0) return false;
            if (sign == 0) sign = s;
            else if (s != sign) return false;
        }
        return true;
    }

    private static double PolygonArea((double X, double Y)[] p)
    {
        double sum = 0;
        for (var i = 0; i < p.Length; i++)
        {
            var a = p[i];
            var b = p[(i + 1) % p.Length];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Abs(sum) / 2;
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double Ratio(double a, double b) => Math.Max(a, b) / Math.Max(1e-9, Math.Min(a, b));
}

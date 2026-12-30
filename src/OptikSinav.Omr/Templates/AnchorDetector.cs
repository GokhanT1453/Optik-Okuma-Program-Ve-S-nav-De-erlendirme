namespace OptikSinav.Omr.Templates;

/// <summary>
/// Fotoğrafta formun 4 dayanak noktasını bulur (görüntüde sol üst, sağ üst, sağ alt, sol alt sırasıyla):
///  1. Köşe işaretleri (dolu kareler) — en hassas yöntem.
///  2. Kâğıdın kenarları — koyu/renkli zemin üzerinde çekilmiş fotoğraflarda.
///  3. Görüntünün kendisi — tarayıcıyla taranmış, kâğıdın tüm görüntüyü kapladığı durumda.
/// Hangi köşenin formun hangi köşesi olduğu (kâğıt ters/yan çekildiyse) okuyucuda yuvarlak düzenine bakılarak çözülür.
/// </summary>
public static class AnchorDetector
{
    public sealed record Result((double X, double Y)[] Corners, AnchorMode Mode, double MarkerSide);

    /// <summary>Şablon oluştururken: en uygun yöntemi kendisi seçer.</summary>
    public static Result DetectAny(GrayImage luma) =>
        TryMarkers(luma) ?? new Result(PaperOrImageCorners(luma), AnchorMode.PaperCorners, 0);

    /// <summary>Okurken: şablonun yöntemiyle.</summary>
    public static (double X, double Y)[] Detect(GrayImage luma, AnchorMode mode)
    {
        if (mode == AnchorMode.CornerMarks)
            return TryMarkers(luma)?.Corners
                   ?? throw new OmrException("Formun köşe işaretleri bulunamadı. Kâğıdın dört köşesi de görünecek şekilde yeniden çekin.");
        return PaperOrImageCorners(luma);
    }

    private static Result? TryMarkers(GrayImage luma)
    {
        var window = Math.Max(15, Math.Min(luma.Width, luma.Height) / 25) | 1;
        var dark = luma.AdaptiveThreshold(window);
        try
        {
            var markers = MarkerDetector.Find(dark, luma.Width, luma.Height);
            var corners = markers.Select(m => (m.X, m.Y)).ToArray();
            // İşaretler kâğıdın köşelerinde olmalı: dörtgen görüntünün en az %25'ini kaplamalı.
            if (QuadArea(corners) < 0.25 * luma.Width * luma.Height) return null;
            return new Result(corners, AnchorMode.CornerMarks, Math.Sqrt(markers.Average(m => m.Area)));
        }
        catch (OmrException)
        {
            return null;
        }
    }

    private static (double X, double Y)[] PaperOrImageCorners(GrayImage luma) =>
        PaperDetector.Find(luma) ??
        [(0, 0), (luma.Width - 1, 0), (luma.Width - 1, luma.Height - 1), (0, luma.Height - 1)];

    internal static double QuadArea((double X, double Y)[] p)
    {
        double s = 0;
        for (var i = 0; i < p.Length; i++)
        {
            var a = p[i];
            var b = p[(i + 1) % p.Length];
            s += a.X * b.Y - b.X * a.Y;
        }
        return Math.Abs(s) / 2;
    }
}

/// <summary>
/// Kâğıdın fotoğraftaki dörtgenini bulur: kâğıt zeminden açıktır. Görüntü küçültülür, Otsu eşiğiyle açık bölgeler
/// ayrılır, en büyük açık bileşenin uç noktaları köşe kabul edilir. Kâğıt görüntünün tamamını kaplıyorsa (tarama)
/// null döner.
/// </summary>
internal static class PaperDetector
{
    private const int WorkSize = 700;

    public static (double X, double Y)[]? Find(GrayImage luma)
    {
        var scale = Math.Min(1.0, WorkSize / (double)Math.Max(luma.Width, luma.Height));
        int w = Math.Max(1, (int)(luma.Width * scale)), h = Math.Max(1, (int)(luma.Height * scale));
        var small = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                small[y * w + x] = luma.SampleBilinear((x + 0.5) / scale, (y + 0.5) / scale);

        var threshold = Otsu(small);
        var bright = new bool[small.Length];
        for (var i = 0; i < small.Length; i++) bright[i] = small[i] > threshold;

        var (pixels, minX, minY, maxX, maxY) = LargestComponent(bright, w, h);
        if (pixels.Count < 0.15 * w * h) return null;

        // Kâğıt dört kenara da değiyorsa taranmış görüntüdür: köşeler görüntünün köşeleri.
        if (minX <= 1 && minY <= 1 && maxX >= w - 2 && maxY >= h - 2) return null;

        (int X, int Y) tl = pixels[0], tr = tl, br = tl, bl = tl;
        foreach (var p in pixels)
        {
            if (p.X + p.Y < tl.X + tl.Y) tl = p;
            if (p.X - p.Y > tr.X - tr.Y) tr = p;
            if (p.X + p.Y > br.X + br.Y) br = p;
            if (p.Y - p.X > bl.Y - bl.X) bl = p;
        }

        var corners = new[] { tl, tr, br, bl }.Select(p => ((p.X + 0.5) / scale, (p.Y + 0.5) / scale)).ToArray();
        return AnchorDetector.QuadArea(corners) < 0.12 * luma.Width * luma.Height ? null : corners;
    }

    private static int Otsu(byte[] data)
    {
        var hist = new int[256];
        foreach (var b in data) hist[b]++;
        double sum = 0;
        for (var i = 0; i < 256; i++) sum += i * hist[i];
        double sumB = 0, best = 0;
        int wB = 0, threshold = 128;
        for (var t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            var wF = data.Length - wB;
            if (wF == 0) break;
            sumB += t * hist[t];
            double mB = sumB / wB, mF = (sum - sumB) / wF;
            var between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; threshold = t; }
        }
        return threshold;
    }

    private static (List<(int X, int Y)> Pixels, int MinX, int MinY, int MaxX, int MaxY) LargestComponent(bool[] mask, int w, int h)
    {
        var visited = new bool[mask.Length];
        var best = new List<(int, int)>();
        int bMinX = 0, bMinY = 0, bMaxX = 0, bMaxY = 0;
        var stack = new Stack<int>();

        for (var start = 0; start < mask.Length; start++)
        {
            if (!mask[start] || visited[start]) continue;
            var comp = new List<(int, int)>();
            int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0;
            visited[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                int x = i % w, y = i / w;
                comp.Add((x, y));
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                if (x > 0 && mask[i - 1] && !visited[i - 1]) { visited[i - 1] = true; stack.Push(i - 1); }
                if (x < w - 1 && mask[i + 1] && !visited[i + 1]) { visited[i + 1] = true; stack.Push(i + 1); }
                if (y > 0 && mask[i - w] && !visited[i - w]) { visited[i - w] = true; stack.Push(i - w); }
                if (y < h - 1 && mask[i + w] && !visited[i + w]) { visited[i + w] = true; stack.Push(i + w); }
            }
            if (comp.Count > best.Count) { best = comp; bMinX = minX; bMinY = minY; bMaxX = maxX; bMaxY = maxY; }
        }
        return (best, bMinX, bMinY, bMaxX, bMaxY);
    }
}

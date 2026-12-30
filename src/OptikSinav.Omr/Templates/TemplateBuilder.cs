using SkiaSharp;

namespace OptikSinav.Omr.Templates;

/// <summary>
/// Şablon oluşturma: boş formun fotoğrafından düzleştirilmiş şablon görüntüsü üretir; kullanıcının çizdiği alanlardan
/// yuvarlak konumlarını hesaplar ve boş formdaki basılı yuvarlaklara oturtur; baskı rengini (mürekkep kanalını) belirler.
/// </summary>
public static class TemplateBuilder
{
    public const int CanonicalWidth = 1000;

    /// <summary>Oturtma yönteminin sürümü. Yöntem değişince artırılır; eski kayıtlar okumadan önce yeniden oturtulur.</summary>
    public const int CurrentFit = 2;
    private const double MinPrintContrast = 8; // basılı çerçevenin kâğıttan en az bu kadar koyu olması beklenir (0-255)
    private const double MarkerMargin = 50; // köşe işaretli formda işaretlerin şablon kenarına uzaklığı
    private const double A4Ratio = 1.41421356;

    public sealed record BlankResult(OmrTemplate Template, byte[] CanonicalJpeg);

    /// <summary>Boş formun fotoğrafı/taramasından yeni şablon (henüz alan yok).</summary>
    public static BlankResult CreateFromBlank(byte[] photo)
    {
        var ch = GrayImage.DecodeChannels(photo);
        var found = AnchorDetector.DetectAny(ch.Luma);
        var c = found.Corners;

        double top = Dist(c[0], c[1]), bottom = Dist(c[3], c[2]), left = Dist(c[0], c[3]), right = Dist(c[1], c[2]);
        var aspect = (left + right) / (top + bottom); // yükseklik / genişlik

        var template = new OmrTemplate { Anchor = found.Mode, Width = CanonicalWidth };
        if (found.Mode == AnchorMode.PaperCorners)
        {
            // Kâğıt kenarından bulunduysa ve oran A4'e yakınsa tam A4 kabul edilir (perspektif ölçüm hatasını giderir).
            if (Math.Abs(aspect - A4Ratio) < 0.07) aspect = A4Ratio;
            else if (Math.Abs(aspect - 1 / A4Ratio) < 0.04) aspect = 1 / A4Ratio;
            template.Height = (int)Math.Round(CanonicalWidth * aspect);
            template.Anchors = [new(0, 0), new(template.Width, 0), new(template.Width, template.Height), new(0, template.Height)];
        }
        else
        {
            var inner = CanonicalWidth - 2 * MarkerMargin;
            template.Height = (int)Math.Round(inner * aspect + 2 * MarkerMargin);
            template.Anchors =
            [
                new(MarkerMargin, MarkerMargin), new(CanonicalWidth - MarkerMargin, MarkerMargin),
                new(CanonicalWidth - MarkerMargin, template.Height - MarkerMargin), new(MarkerMargin, template.Height - MarkerMargin)
            ];
            template.AnchorMarkerSize = found.MarkerSide * inner / ((top + bottom) / 2);
        }

        var h = Homography.FromPoints(template.Anchors, c);
        return new BlankResult(template, ch.WarpToJpeg(h, template.Width, template.Height));
    }

    /// <summary>Şablonu 90° saat yönünde döndürür (boş form yan çekildiyse). Tanımlı alanlar silinir.</summary>
    public static BlankResult Rotate(OmrTemplate t, byte[] canonicalJpeg)
    {
        using var source = SKBitmap.Decode(canonicalJpeg) ?? throw new OmrException("Şablon görüntüsü okunamadı.");
        using var rotated = new SKBitmap(source.Height, source.Width);
        using (var canvas = new SKCanvas(rotated))
        {
            canvas.Translate(rotated.Width, 0);
            canvas.RotateDegrees(90);
            canvas.DrawBitmap(source, 0, 0);
        }
        using var image = SKImage.FromBitmap(rotated);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 88);

        // (x, y) → (H − y, x); köşe sırası yeni çerçevede sol üst, sağ üst, sağ alt, sol alt olacak şekilde kaydırılır.
        PointMm Rot(PointMm p) => new(t.Height - p.Y, p.X);
        var a = t.Anchors;
        var result = new OmrTemplate
        {
            Width = t.Height,
            Height = t.Width,
            Anchor = t.Anchor,
            AnchorMarkerSize = t.AnchorMarkerSize,
            Anchors = [Rot(a[3]), Rot(a[0]), Rot(a[1]), Rot(a[2])]
        };
        return new BlankResult(result, data.ToArray());
    }

    /// <summary>
    /// Alanların yuvarlaklarını hesaplar, boş formdaki basılı yuvarlaklara oturtur, mürekkep kanalını ve her yuvarlağın
    /// boş formdaki doluluğunu (basılı harf vb.) belirler. Kullanıcı alanları her kaydettiğinde çağrılır.
    /// </summary>
    public static void Prepare(OmrTemplate t, byte[] canonicalJpeg)
    {
        var ch = GrayImage.DecodeChannels(canonicalJpeg, maxSide: 8000);
        if (ch.Width != t.Width || ch.Height != t.Height)
            throw new OmrException("Şablon görüntüsü ile şablon boyutu uyuşmuyor.");

        foreach (var r in t.Regions)
        {
            r.X = Math.Clamp(r.X, 0, t.Width - 2);
            r.Y = Math.Clamp(r.Y, 0, t.Height - 2);
            r.W = Math.Clamp(r.W, 2, t.Width - r.X);
            r.H = Math.Clamp(r.H, 2, t.Height - r.Y);
            r.Bubbles.Clear();
            if (r.Type == RegionType.Name) continue;

            if (r.Type == RegionType.StudentNumber)
            {
                // Numara ızgarası: her hane için 0-9. Seçenek ekseni 10 olmalı.
                if (r.ChoicesAcross) r.Columns = 10; else r.Rows = 10;
            }
            else if (r.Type == RegionType.Booklet)
            {
                if (r.ChoicesAcross) r.Rows = 1; else r.Columns = 1;
                if (r.ChoiceCount is < 2 or > 5) throw new OmrException("Kitapçık türü alanında 2-5 yuvarlak olmalı.");
                r.Options = "ABCDE"[..r.ChoiceCount];
                r.FirstQuestion = 1;
                GrowSingleLine(t, r);
            }
            r.Rows = Math.Clamp(r.Rows, 1, 100);
            r.Columns = Math.Clamp(r.Columns, 1, 100);
            if (r.Type == RegionType.Answers)
            {
                if (r.ChoiceCount > 5)
                    throw new OmrException($"Cevap alanında en fazla 5 şık olabilir ({r.ChoiceCount} tanımlandı).");
                r.Options = "ABCDE"[..r.ChoiceCount];
                r.FirstQuestion = Math.Max(1, r.FirstQuestion);
            }
        }
        Parallel.ForEach(t.Regions.Where(r => r.Type != RegionType.Name), r => Snap(r, ch.Luma));

        t.Ink = DetectInk(t, ch);
        ComputeBlankFill(t, ch.Get(t.Ink));
        t.FitVersion = CurrentFit;
    }

    /// <summary>
    /// Tek sıralı alan yuvarlakların kenarından dar çizildiyse, yuvarlaklar sığacak kadar (sıradaki aralık kadar) genişletilir.
    /// </summary>
    private static void GrowSingleLine(OmrTemplate t, TemplateRegion r)
    {
        if (r.ChoicesAcross && r.H < r.CellW)
        {
            var grow = r.CellW - r.H;
            r.Y = Math.Clamp(r.Y - grow / 2, 0, Math.Max(0, t.Height - r.CellW));
            r.H = Math.Min(r.CellW, t.Height - r.Y);
        }
        else if (!r.ChoicesAcross && r.W < r.CellH)
        {
            var grow = r.CellH - r.W;
            r.X = Math.Clamp(r.X - grow / 2, 0, Math.Max(0, t.Width - r.CellH));
            r.W = Math.Min(r.CellH, t.Width - r.X);
        }
    }

    /// <summary>
    /// Alanın ızgarasını basılı yuvarlaklara oturtur. Kullanıcının çizdiği dikdörtgen ızgaraya tam uymaz: soru
    /// numaralarını veya başlık satırını da içine alabilir ya da yuvarlakların kenarından kesebilir. Bu yüzden satır ve
    /// sütun ARALIĞI da aranır; yalnızca kaydırmak yetmez (aralık yanlışsa uçtaki şıklar yan yuvarlağa kayar).
    ///  1) kaba: dikdörtgenin iki ucunda ne kadar boşluk (veya taşma) olduğu, yuvarlak boyutuyla birlikte
    ///  2) ince: merkez, aralık, yatıklık ve yarıçaplar küçük adımlarla iyileştirilir
    ///  3) her yuvarlak kendi basılı çerçevesine
    /// </summary>
    private static void Snap(TemplateRegion r, GrayImage luma)
    {
        var g = CoarseGrid(r, luma);
        RefineGrid(g, r.Rows, r.Columns, luma);
        if (FixOffByOne(g, r.Rows, r.Columns, luma)) RefineGrid(g, r.Rows, r.Columns, luma);

        double m = Math.Min(g.PitchX, g.PitchY), step = Math.Max(0.5, 0.03 * m);
        for (var row = 0; row < r.Rows; row++)
            for (var col = 0; col < r.Columns; col++)
            {
                var (bx, by) = g.Center(row, col, r.Rows, r.Columns);
                double bs = double.MinValue, fx = bx, fy = by;
                for (var ox = -0.12 * m; ox <= 0.12 * m; ox += step)
                    for (var oy = -0.12 * m; oy <= 0.12 * m; oy += step)
                    {
                        var s = TemplateScoring.FitScore(luma, bx + ox, by + oy, g.Rx, g.Ry, g.Box);
                        if (s > bs) { bs = s; fx = bx + ox; fy = by + oy; }
                    }

                int item = r.ChoicesAcross ? row : col, choice = r.ChoicesAcross ? col : row;
                r.Bubbles.Add(new TemplateBubble
                {
                    X = Math.Round(fx, 2), Y = Math.Round(fy, 2),
                    Item = r.Type == RegionType.Answers ? r.FirstQuestion + item : item,
                    Choice = choice
                });
            }
        r.BubbleRx = Math.Round(g.Rx, 2);
        r.BubbleRy = Math.Round(g.Ry, 2);
        r.FitQuality = r.Bubbles.Average(b => TemplateScoring.FitScore(luma, b.X, b.Y, g.Rx, g.Ry, g.Box) >= MinPrintContrast ? 1.0 : 0.0);
    }

    /// <summary>Yuvarlak ızgarası: merkez, aralık, yatıklık (ızgaranın bir ucundan diğerine toplam kayma) ve yarıçaplar.</summary>
    private sealed class Grid
    {
        // 0-1 merkez, 2-3 aralık, 4 sütunların yatıklığı (x), 5 satırların yatıklığı (y), 6-7 yarıçap
        public readonly double[] P = new double[8];

        /// <summary>Yuvarlak yerine dikdörtgen kutucuk.</summary>
        public bool Box;

        public double PitchX => P[2];
        public double PitchY => P[3];
        public double Rx => P[6];
        public double Ry => P[7];

        public (double X, double Y) Center(int row, int col, int rows, int cols)
        {
            double u = col - (cols - 1) / 2.0, v = row - (rows - 1) / 2.0;
            return (P[0] + u * P[2] + v / Math.Max(1, rows - 1) * P[4], P[1] + v * P[3] + u / Math.Max(1, cols - 1) * P[5]);
        }
    }

    private static Grid CoarseGrid(TemplateRegion r, GrayImage luma)
    {
        double cw = r.CellW, chh = r.CellH, m = Math.Min(cw, chh);

        // Oturtma puanı bir kez haritalanır (çizilen alan + kenar payı); ızgara denemeleri yalnızca haritaya bakar.
        var cell = Math.Max(0.5, m / 12);
        double left = r.X - 0.8 * cw, top = r.Y - 0.8 * chh;
        int mw = (int)((r.W + 1.6 * cw) / cell) + 1, mh = (int)((r.H + 1.6 * chh) / cell) + 1;

        // Yalnızca bir satır/sütun varsa aralık anlamsızdır: hücre korunur, yalnızca kaydırılır.
        static List<(double Start, double Pitch, double Cost)> Axis(double origin, double length, int n)
        {
            var list = new List<(double, double, double)>();
            if (n == 1)
            {
                for (var d = -0.45; d <= 0.451; d += 0.09) list.Add((origin + (0.5 + d) * length, length, Math.Abs(d)));
                return list;
            }
            // before/after: dikdörtgenin başında ve sonunda ızgaraya ait olmayan boşluk (hücre cinsinden; eksi = taşma)
            for (var i = -4; i <= 11; i++)
                for (var j = -4; j <= 11; j++)
                {
                    double before = i * 0.15, after = j * 0.15;
                    if (before + after > 1.8) continue;
                    var pitch = length / (n + before + after);
                    list.Add((origin + (before + 0.5) * pitch, pitch, Math.Abs(before) + Math.Abs(after)));
                }
            return list;
        }
        var xs = Axis(r.X, r.W, r.Columns);
        var ys = Axis(r.Y, r.H, r.Rows);

        // Büyük alanlarda her satıra bakmak gerekmez; uçlar mutlaka dahil edilir.
        static int[] Pick(int n, int max) => n <= max
            ? Enumerable.Range(0, n).ToArray()
            : Enumerable.Range(0, max).Select(i => (int)Math.Round(i * (n - 1.0) / (max - 1))).Distinct().ToArray();
        int[] rows = Pick(r.Rows, 13), cols = Pick(r.Columns, 13);

        var best = double.MinValue;
        var g = new Grid();
        double[] radii = [0.24, 0.32, 0.40, 0.46];
        foreach (var box in new[] { false, true })
            foreach (var fx in radii)
                foreach (var fy in radii)
                {
                    double rx = fx * m, ry = fy * m;
                    if (rx / ry is > 1.8 or < 1 / 1.8) continue;
                    var map = new float[mw * mh];
                    for (var j = 0; j < mh; j++)
                        for (var i = 0; i < mw; i++)
                            map[j * mw + i] = (float)TemplateScoring.FitScore(luma, left + i * cell, top + j * cell, rx, ry, box);
                    // Kâğıt hafif yatık / kıvrık olabilir: her nokta yakın çevresinin en iyisini alır.
                    map = LocalMax(map, mw, mh, 2);

                    foreach (var (y0, py, cy) in ys)
                        foreach (var (x0, px, cx) in xs)
                        {
                            double sum = 0;
                            foreach (var row in rows)
                            {
                                var j = (int)((y0 + row * py - top) / cell + 0.5);
                                if (j < 0 || j >= mh) continue;
                                foreach (var col in cols)
                                {
                                    var i = (int)((x0 + col * px - left) / cell + 0.5);
                                    if (i >= 0 && i < mw) sum += map[j * mw + i];
                                }
                            }
                            // Yakın puanlarda kullanıcının çizdiğine en yakın ızgara yeğlenir.
                            var s = sum / (rows.Length * cols.Length) * (1 - 0.01 * (cx + cy));
                            if (s <= best) continue;
                            best = s;
                            g.P[0] = x0 + (r.Columns - 1) / 2.0 * px;
                            g.P[1] = y0 + (r.Rows - 1) / 2.0 * py;
                            g.P[2] = px; g.P[3] = py;
                            g.P[6] = rx; g.P[7] = ry;
                            g.Box = box;
                        }
                }
        return g;
    }

    /// <summary>
    /// Izgara bir satır/sütun kaymış olabilir (uçtaki sıra boşta kalır, diğer uçta basılı bir sıra açıkta kalır).
    /// Komşu konum en az yarım sıralık daha iyi oturuyorsa oraya geçilir.
    /// </summary>
    private static bool FixOffByOne(Grid g, int rows, int cols, GrayImage luma)
    {
        double x0 = g.P[0], y0 = g.P[1], start = GridScore(g, rows, cols, luma, tolerance: 0.12), best = start;
        double bx = x0, by = y0;
        foreach (var (dr, dc) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
        {
            if (dr != 0 && rows == 1 || dc != 0 && cols == 1) continue;
            g.P[0] = x0 + dc * g.PitchX;
            g.P[1] = y0 + dr * g.PitchY;
            var s = GridScore(g, rows, cols, luma, tolerance: 0.12);
            if (s <= best || s < start * (1 + 0.5 / (dr != 0 ? rows : cols))) continue;
            best = s; bx = g.P[0]; by = g.P[1];
        }
        g.P[0] = bx; g.P[1] = by;
        return best > start;
    }

    /// <summary>Izgaranın toplam oturma puanı. tolerance: her yuvarlağın çevresinde aranan pay (aralığın oranı).</summary>
    private static double GridScore(Grid g, int rows, int cols, GrayImage luma, double tolerance = 0)
    {
        double sum = 0, reach = tolerance * Math.Min(g.PitchX, g.PitchY);
        for (var row = 0; row < rows; row++)
            for (var col = 0; col < cols; col++)
            {
                var (x, y) = g.Center(row, col, rows, cols);
                if (reach <= 0) { sum += TemplateScoring.FitScore(luma, x, y, g.Rx, g.Ry, g.Box); continue; }
                var best = double.MinValue;
                for (var i = -2; i <= 2; i++)
                    for (var j = -2; j <= 2; j++)
                        best = Math.Max(best, TemplateScoring.FitScore(luma, x + i / 2.0 * reach, y + j / 2.0 * reach, g.Rx, g.Ry, g.Box));
                sum += best;
            }
        return sum;
    }

    private static float[] LocalMax(float[] map, int w, int h, int k)
    {
        var tmp = new float[map.Length];
        var result = new float[map.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var v = float.MinValue;
                for (var i = Math.Max(0, x - k); i <= Math.Min(w - 1, x + k); i++) v = Math.Max(v, map[y * w + i]);
                tmp[y * w + x] = v;
            }
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var v = float.MinValue;
                for (var j = Math.Max(0, y - k); j <= Math.Min(h - 1, y + k); j++) v = Math.Max(v, tmp[j * w + x]);
                result[y * w + x] = v;
            }
        return result;
    }

    /// <summary>
    /// Her yuvarlak daralan bir pencerede kendi yerini bulur; ızgara (merkez, aralık, yatıklık) bu yerlere en küçük
    /// karelerle yeniden uydurulur. Sonunda yarıçap ince ayarlanır.
    /// </summary>
    private static void RefineGrid(Grid g, int rows, int cols, GrayImage luma)
    {
        foreach (var window in new[] { 0.30, 0.22, 0.15 })
        {
            var m = Math.Min(g.PitchX, g.PitchY);
            var step = Math.Max(0.5, 0.04 * m);
            var found = new List<(double U, double V, double X, double Y, double W)>();
            for (var row = 0; row < rows; row++)
                for (var col = 0; col < cols; col++)
                {
                    var (bx, by) = g.Center(row, col, rows, cols);
                    double bs = 0, fx = bx, fy = by;
                    for (var ox = -window * m; ox <= window * m; ox += step)
                        for (var oy = -window * m; oy <= window * m; oy += step)
                        {
                            var s = TemplateScoring.FitScore(luma, bx + ox, by + oy, g.Rx, g.Ry, g.Box);
                            if (s > bs) { bs = s; fx = bx + ox; fy = by + oy; }
                        }
                    if (bs > 0) found.Add((col - (cols - 1) / 2.0, row - (rows - 1) / 2.0, fx, fy, bs));
                }
            if (found.Count < Math.Min(3, rows * cols)) return; // iki yuvarlaklı kitapçık alanında iki nokta yeter

            // x = P0 + u·P2 + v·a,  y = P1 + v·P3 + u·b
            var fitX = FitPlane(found.Select(f => (f.U, f.V, f.X, f.W)).ToList());
            var fitY = FitPlane(found.Select(f => (f.U, f.V, f.Y, f.W)).ToList());
            g.P[0] = fitX.C;
            g.P[1] = fitY.C;
            if (cols > 1) { g.P[2] = fitX.A; g.P[5] = fitY.A * (cols - 1); }
            if (rows > 1) { g.P[3] = fitY.B; g.P[4] = fitX.B * (rows - 1); }

            var best = Score();
            for (var delta = 0.06 * m; delta > 0.01 * m; delta /= 2)
                foreach (var k in new[] { 6, 7, 6, 7 })
                    foreach (var sign in new[] { 1, -1 })
                    {
                        var old = g.P[k];
                        g.P[k] = Math.Clamp(old + sign * delta, 0.18 * m, 0.5 * (k == 6 ? g.PitchX : g.PitchY));
                        var s = Score();
                        if (s > best) best = s; else g.P[k] = old;
                    }
        }

        double Score() => GridScore(g, rows, cols, luma);
    }

    /// <summary>z = C + A·u + B·v ağırlıklı en küçük kareler; ilk uydurmadan çok sapan noktalar atılıp yinelenir.</summary>
    private static (double A, double B, double C) FitPlane(List<(double U, double V, double Z, double W)> points)
    {
        var use = points;
        double a = 0, b = 0, c = 0;
        for (var pass = 0; pass < 2; pass++)
        {
            double w = use.Sum(p => p.W), mu = use.Sum(p => p.W * p.U) / w, mv = use.Sum(p => p.W * p.V) / w, mz = use.Sum(p => p.W * p.Z) / w;
            double uu = 0, uv = 0, vv = 0, uz = 0, vz = 0;
            foreach (var p in use)
            {
                double du = p.U - mu, dv = p.V - mv, dz = p.Z - mz;
                uu += p.W * du * du; uv += p.W * du * dv; vv += p.W * dv * dv; uz += p.W * du * dz; vz += p.W * dv * dz;
            }
            var det = uu * vv - uv * uv;
            if (Math.Abs(det) > 1e-9) { a = (uz * vv - vz * uv) / det; b = (vz * uu - uz * uv) / det; }
            else { a = uu > 1e-9 ? uz / uu : 0; b = vv > 1e-9 ? vz / vv : 0; }
            c = mz - a * mu - b * mv;

            var residuals = points.Select(p => Math.Abs(p.Z - (c + a * p.U + b * p.V))).ToList();
            var limit = Math.Max(0.5, 2.5 * Median(residuals));
            use = points.Where((_, i) => residuals[i] <= limit).ToList();
            if (use.Count < 3) break;
        }
        return (a, b, c);
    }
    /// <summary>
    /// Baskının neredeyse kaybolduğu renk kanalını bulur (pembe/kırmızı baskıda kırmızı kanal, mavi baskıda mavi kanal).
    /// Siyah baskıda tüm kanallar benzer olduğundan parlaklık kullanılır.
    /// </summary>
    private static InkChannel DetectInk(OmrTemplate t, ColorChannels ch) => ChooseInk(MeasureInkContrast(t, ch));

    internal static Dictionary<InkChannel, double> MeasureInkContrast(OmrTemplate t, ColorChannels ch)
    {
        var channels = new[] { InkChannel.Luma, InkChannel.Red, InkChannel.Green, InkChannel.Blue };
        var contrast = new Dictionary<InkChannel, double>();
        var points = t.BubbleRegions.SelectMany(r => r.Bubbles.Take(60).SelectMany(b => TemplateScoring.RingAndOuter(b.X, b.Y, r.BubbleRx, r.BubbleRy))).ToList();
        foreach (var c in channels)
        {
            if (points.Count == 0) { contrast[c] = 0; continue; }
            var img = ch.Get(c);
            var ring = points.Where(p => p.OnRing).Average(p => (double)img.SampleBilinear(p.X, p.Y));
            var paper = Median(points.Where(p => !p.OnRing).Select(p => (double)img.SampleBilinear(p.X, p.Y)));
            contrast[c] = paper - ring;
        }
        return contrast;
    }

    private static InkChannel ChooseInk(Dictionary<InkChannel, double> contrast)
    {
        var channels = new[] { InkChannel.Red, InkChannel.Green, InkChannel.Blue };
        var luma = contrast[InkChannel.Luma];
        if (luma < 12) return InkChannel.Luma;
        // Siyah baskıda kanallar parlaklıkla neredeyse aynıdır (oran ≈ 1). İnce renkli çizgilerde JPEG renk alt örneklemesi
        // rengi bulaştırdığı için baskı hiçbir kanalda tamamen kaybolmaz; belirgin düşüş (%30+) yeterli kabul edilir.
        var faintest = channels.MinBy(c => contrast[c]);
        return contrast[faintest] < 0.7 * luma ? faintest : InkChannel.Luma;
    }

    private static void ComputeBlankFill(OmrTemplate t, GrayImage ink)
    {
        var dark = ink.AdaptiveThreshold(InkWindow(t, 1.0));
        Mapper id = (x, y) => (x, y);
        foreach (var r in t.BubbleRegions)
            foreach (var b in r.Bubbles)
                b.BlankFill = Math.Round(TemplateScoring.FillFraction(dark, ink.Width, ink.Height, id, b.X, b.Y, r.BubbleRx, r.BubbleRy), 3);
    }

    /// <summary>Uyarlamalı eşik penceresi: yuvarlak boyutunun ~6 katı (piksel ölçeğiyle).</summary>
    internal static int InkWindow(OmrTemplate t, double pxPerUnit)
    {
        var sizes = t.BubbleRegions.Select(r => Math.Min(r.BubbleRx, r.BubbleRy)).DefaultIfEmpty(8).OrderBy(v => v).ToList();
        var w = (int)(6 * sizes[sizes.Count / 2] * pxPerUnit);
        return Math.Clamp(w, 15, 151) | 1;
    }

    private static double Median(IEnumerable<double> values)
    {
        var s = values.OrderBy(v => v).ToList();
        return s.Count == 0 ? 0 : s[s.Count / 2];
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

using System.Numerics;

namespace OptikSinav.Omr.Templates;

/// <summary>
/// Formu kâğıdın kenarından değil, üzerindeki BASKIDAN hizalar: şablon görüntüsündeki ayırt edici noktalar (başlık
/// yazıları, kutu köşeleri, soru numaraları) fotoğrafta aranır ve eşleşmelerden perspektif dönüşümü bulunur.
/// Kâğıdın kenarı kadraj dışında kaldığında veya form başka bir kâğıda küçültülerek basıldığında (fotokopi, çıktı)
/// kâğıt köşeleri işe yaramaz; bu yöntem o durumlarda da çalışır.
///
/// Adımlar: köşe noktaları (Harris) → 256 bitlik yama tanımlayıcıları (BRIEF) → en yakın eşleşme (oran testi) →
/// iki noktadan benzerlik dönüşümü ile rastgele örnekleme (RANSAC) → en küçük karelerle homografi → noktaların
/// beklendikleri yerin çevresinde yeniden aranması (eşleşmeler formun tamamına yayılır, dönüşüm kesinleşir).
/// </summary>
internal static class PrintAligner
{
    private const int PatchRadius = 24;
    private const int TemplatePoints = 1600;
    private const int PhotoPointsPerLevel = 1500;
    private const int MinInliers = 8;        // kaba hizalama için

    /// <summary>Yerinde aramada noktaların en az bu kadarı bulunmalı: doğru yerleşimde soluk çıktıda bile %18-20, yanlışta %5 civarı.</summary>
    private const double MinFoundShare = 0.10;

    private const float MinCorner = 5e4f; // düz kâğıdın gürültüsünü eler; soluk baskının köşeleri kalmalı

    /// <summary>Yamadaki karşılaştırılacak nokta çiftleri; sabit tohumla üretilir ki sonuç her zaman aynı olsun.</summary>
    private static readonly (float Ax, float Ay, float Bx, float By)[] Pattern = BuildPattern();

    internal readonly record struct Feature(double X, double Y, double Scale, Bits256 Bits);
    internal readonly record struct Bits256(ulong A, ulong B, ulong C, ulong D)
    {
        public int Distance(in Bits256 o) => BitOperations.PopCount(A ^ o.A) + BitOperations.PopCount(B ^ o.B)
                                           + BitOperations.PopCount(C ^ o.C) + BitOperations.PopCount(D ^ o.D);
    }

    private readonly record struct Match(double Tx, double Ty, double Px, double Py, double Scale);

    /// <summary>Bulunan hizalama. Points: şablondaki aranan noktalar ve fotoğrafta beklendiği yerde bulunup bulunmadıkları.</summary>
    internal sealed record Alignment(Homography H, IReadOnlyList<(double X, double Y, bool Found)> Points)
    {
        public int Inliers { get; } = Points.Count(p => p.Found);

        /// <summary>Aranan noktaların bulunan payı (0-1).</summary>
        public double Share => Points.Count == 0 ? 0 : (double)Inliers / Points.Count;
    }

    /// <summary>Aranacak baskı: şablonun küçültülmüş görüntüsü ve ayırt edici noktaları.</summary>
    internal sealed class Print
    {
        internal GrayImage Small { get; }
        internal double Scale { get; }
        internal List<(int X, int Y)> Keys { get; }

        public Print(GrayImage template)
        {
            // Şablon uzun kenarı ~1000 piksele getirilir; fotoğraf ise farklı ölçeklerde denenir (formun kapladığı alan bilinmez).
            Scale = Math.Min(1, 1000.0 / Math.Max(template.Width, template.Height));
            Small = Blur(Shrink(template, Scale));
            Keys = FindKeyPoints(Small, TemplatePoints);
        }
    }

    /// <summary>Fotoğrafın noktaları; aynı fotoğraf birden çok baskıyla karşılaştırılacaksa bir kez çıkarılır.</summary>
    internal sealed class Photo
    {
        internal Feature[] Features { get; }

        public Photo(GrayImage photo)
        {
            var scales = Enumerable.Range(0, 8).Select(i => Math.Pow(1.2, -i)).Where(s => Math.Max(photo.Width, photo.Height) * s > 400).ToArray();
            Features = scales.AsParallel().AsOrdered().SelectMany(s =>
            {
                var level = Blur(Shrink(photo, s));
                return FindKeyPoints(level, PhotoPointsPerLevel).Select(k => new Feature((k.X + 0.5) / s - 0.5, (k.Y + 0.5) / s - 0.5, 1 / s, Describe(level, k.X, k.Y, 0)));
            }).ToArray();
        }
    }

    /// <summary>Şablon → fotoğraf dönüşümü; yeterli eşleşme yoksa null. Kâğıt ters veya yan çekilmiş olabilir.</summary>
    public static Alignment? Align(GrayImage template, GrayImage photo) => Align(new Print(template), new Photo(photo));

    /// <param name="enough">
    /// Bir yönde noktaların bu kadarı bulunduysa öteki yönler denenmez. Yazı dolu sayfada zaman kazandırır; birbirine benzeyen
    /// yuvarlaklarla dolu formda bütün yönler karşılaştırılmalıdır (varsayılan).
    /// </param>
    public static Alignment? Align(Print print, Photo photo, double enough = double.PositiveInfinity)
    {
        var (small, ts, templateKeys, photoFeatures) = (print.Small, print.Scale, print.Keys, photo.Features);
        if (photoFeatures.Length < MinInliers) return null;

        var candidates = new List<Alignment>();
        foreach (var quarter in new[] { 0, 180, 90, 270 })
        {
            // Yama tanımlayıcısı ~10° eğikliğe dayanır; daha eğik kâğıtlar için üç açı denenir.
            var matches = new[] { 0, -14, 14 }.AsParallel().AsOrdered()
                .SelectMany(tilt => FindMatches(small, templateKeys, ts, photoFeatures, (quarter + tilt) * Math.PI / 180)).ToList();
            // Az eşleşmeli formda en kalabalık aday bir satır kaymış olabilir; doğru yerleşimde yerinde arama en çok noktayı
            // bulur. Bu yüzden ilk iyi adayda (veya yönde) durulmaz, hepsi karşılaştırılır.
            foreach (var rough in Estimate(matches, quarter * Math.PI / 180))
                if (Guide(rough, small, templateKeys, ts, photoFeatures) is { } f) candidates.Add(f);
            if (candidates.Any(c => c.Inliers >= enough * templateKeys.Count)) break;
        }

        // Yerleşim önce formun bir bölümüne oturmuş olabilir; eşleşme arttıkça yinelenerek kalanına yayılır.
        Alignment? best = null;
        foreach (var candidate in candidates.OrderByDescending(c => c.Inliers).Take(4))
        {
            var current = candidate;
            for (var i = 0; i < 6; i++)
            {
                if (Guide(current.H, small, templateKeys, ts, photoFeatures) is not { } next || next.Inliers <= current.Inliers) break;
                current = next;
            }
            if (best is null || current.Inliers > best.Inliers) best = current;
        }
        return best?.Inliers >= MinFoundShare * templateKeys.Count ? best : null;
    }

    // ------------------------------------------------------------------ Eşleştirme

    private static List<Match> FindMatches(GrayImage template, List<(int X, int Y)> keys, double ts, Feature[] photo, double angle)
    {
        var result = new List<Match>();
        var distances = new int[photo.Length];
        foreach (var (x, y) in keys)
        {
            var bits = Describe(template, x, y, angle);
            int best = int.MaxValue, at = -1;
            for (var i = 0; i < photo.Length; i++)
            {
                var d = distances[i] = bits.Distance(photo[i].Bits);
                if (d < best) { best = d; at = i; }
            }
            if (best > 72) continue;

            // Oran testi: fotoğrafın BAŞKA bir yerinde benzer nokta varsa (tekrar eden yuvarlaklar gibi) eşleşme güvenilmezdir.
            var f = photo[at];
            var limit = best / 0.82;
            var unique = true;
            for (var i = 0; i < photo.Length && unique; i++)
                if (distances[i] < limit && Math.Abs(photo[i].X - f.X) + Math.Abs(photo[i].Y - f.Y) > 12 * f.Scale) unique = false;
            if (unique) result.Add(new Match((x + 0.5) / ts - 0.5, (y + 0.5) / ts - 0.5, f.X, f.Y, f.Scale * ts));
        }
        return result;
    }

    /// <summary>Kaba dönüşüm adayları, en çok eşleşenden başlayarak (birbirinden belirgin farklı en fazla 5 yerleşim).</summary>
    private static List<Homography> Estimate(List<Match> m, double angle)
    {
        var result = new List<Homography>();
        if (m.Count < MinInliers) return result;
        var extent = m.Max(p => Math.Max(p.Tx, p.Ty));
        var random = new Random(20261222);
        var hypotheses = new List<(int Count, Complex K, Complex Shift)>();
        for (var iteration = 0; iteration < 4000; iteration++)
        {
            var a = m[random.Next(m.Count)];
            var b = m[random.Next(m.Count)];
            var dt = new Complex(b.Tx - a.Tx, b.Ty - a.Ty);
            if (dt.Magnitude < 0.12 * extent) continue;
            var k = new Complex(b.Px - a.Px, b.Py - a.Py) / dt; // döndürme + ölçek
            if (k.Magnitude < 0.6 * a.Scale || k.Magnitude > 1.7 * a.Scale) continue;
            var turn = Math.IEEERemainder(k.Phase - angle, 2 * Math.PI);
            if (Math.Abs(turn) > 0.55) continue;

            var shift = new Complex(a.Px, a.Py) - k * new Complex(a.Tx, a.Ty);
            var count = m.Count(p => Fits(p, k, shift));
            if (count >= MinInliers) hypotheses.Add((count, k, shift));
        }

        var chosen = new List<(Complex K, Complex Shift)>();
        foreach (var (_, k, shift) in hypotheses.OrderByDescending(x => x.Count))
        {
            // Formun dört köşesini neredeyse aynı yere götüren aday yeni bir yerleşim değildir.
            var corners = new[] { Complex.Zero, new(extent, 0), new Complex(extent, extent), new(0, extent) };
            if (chosen.Any(c => corners.All(p => (k * p + shift - c.K * p - c.Shift).Magnitude < 0.02 * extent * k.Magnitude))) continue;
            chosen.Add((k, shift));
            if (Refine(m.Where(p => Fits(p, k, shift)).ToList()) is { } h) result.Add(h);
            // Az ve bir köşede toplanmış eşleşmede perspektif uydurma formun kalanını saptırır; yalın dönüşüm daha güvenli başlangıçtır.
            result.Add(Homography.FromPoints(corners.Select(p => new PointMm(p.Real, p.Imaginary)).ToList(),
                corners.Select(p => k * p + shift).Select(p => (p.Real, p.Imaginary)).ToArray()));
            if (chosen.Count == 5) break;
        }
        return result;

        bool Fits(Match p, Complex k, Complex shift)
        {
            var e = k * new Complex(p.Tx, p.Ty) + shift - new Complex(p.Px, p.Py);
            var tolerance = 0.035 * extent * k.Magnitude; // perspektif payı
            return e.Real * e.Real + e.Imaginary * e.Imaginary < tolerance * tolerance;
        }

        // Perspektif eklenerek daralan paylarla yeniden uydurma
        Homography? Refine(List<Match> set)
        {
            Homography? h = null;
            foreach (var limit in new[] { 0.02, 0.01, 0.006, 0.006 })
            {
                try { h = Homography.Fit(set.Select(p => (new PointMm(p.Tx, p.Ty), (p.Px, p.Py))).ToList()); }
                catch (OmrException) { return null; }
                set = m.Where(p =>
                {
                    var (x, y) = h.Map(p.Tx, p.Ty);
                    return Math.Sqrt((x - p.Px) * (x - p.Px) + (y - p.Py) * (y - p.Py)) < limit * extent * p.Scale;
                }).ToList();
                if (set.Count < MinInliers) return null;
            }
            return h;
        }
    }
    /// <summary>
    /// Kaba dönüşümden sonra her şablon noktası fotoğrafta beklendiği yerin yakınında yeniden aranır. Yer bilindiği için
    /// tekrar eden yuvarlak ve harfler de kullanılabilir; pay, komşu yuvarlağa atlamayacak kadar dardır.
    /// </summary>
    private static Alignment? Guide(Homography h, GrayImage template, List<(int X, int Y)> keys, double ts, Feature[] photo)
    {
        double extent = Math.Max(template.Width, template.Height) / ts;
        List<Match> all = [], set = [];
        foreach (var radius in new[] { 0.012, 0.008, 0.005 })
        {
            var current = h;
            all = keys.AsParallel().AsOrdered().Select(k =>
            {
                double tx = (k.X + 0.5) / ts - 0.5, ty = (k.Y + 0.5) / ts - 0.5;
                var (px, py) = current.Map(tx, ty);
                var (qx, qy) = current.Map(tx + 10, ty); // yerel ölçek ve dönüklük
                var scale = Math.Sqrt((qx - px) * (qx - px) + (qy - py) * (qy - py)) / 10;
                var bits = Describe(template, k.X, k.Y, Math.Atan2(qy - py, qx - px));
                var reach = radius * extent * scale;
                int best = 81, at = -1;
                for (var i = 0; i < photo.Length; i++)
                {
                    if (Math.Abs(photo[i].X - px) > reach || Math.Abs(photo[i].Y - py) > reach) continue;
                    if (photo[i].Scale * ts > 1.35 * scale || photo[i].Scale * ts < scale / 1.35) continue;
                    var d = bits.Distance(photo[i].Bits);
                    if (d < best) { best = d; at = i; }
                }
                return at < 0 ? new Match(tx, ty, 0, 0, 0) : new Match(tx, ty, photo[at].X, photo[at].Y, scale);
            }).ToList();
            var found = all.Where(m => m.Scale > 0).ToList();

            // Yanlış eşleşmeler ayıklanarak iki kez uydurulur.
            set = found;
            foreach (var limit in new[] { radius * 0.6, radius * 0.4 })
            {
                if (set.Count < MinInliers) return null;
                try { h = Homography.Fit(set.Select(p => (new PointMm(p.Tx, p.Ty), (p.Px, p.Py))).ToList()); }
                catch (OmrException) { return null; }
                set = found.Where(p =>
                {
                    var (x, y) = h.Map(p.Tx, p.Ty);
                    return Math.Sqrt((x - p.Px) * (x - p.Px) + (y - p.Py) * (y - p.Py)) < limit * extent * p.Scale;
                }).ToList();
            }
        }
        var hits = set.ToHashSet();
        return new Alignment(h, all.Select(m => (m.Tx, m.Ty, hits.Contains(m))).ToList());
    }

    // ------------------------------------------------------------------ Noktalar ve tanımlayıcılar

    /// <summary>Harris köşeleri; görüntüye dengeli dağılsın diye karelere bölünüp her kareden en güçlüler alınır.</summary>
    private static List<(int X, int Y)> FindKeyPoints(GrayImage img, int count)
    {
        int w = img.Width, h = img.Height;
        var margin = PatchRadius + 2;
        if (w <= 2 * margin || h <= 2 * margin) return [];

        // Yapı tensörünün 5×5 penceredeki toplamları
        float[] xx = new float[w * h], yy = new float[w * h], xy = new float[w * h];
        for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                float gx = img[x + 1, y] - img[x - 1, y], gy = img[x, y + 1] - img[x, y - 1];
                var i = y * w + x;
                xx[i] = gx * gx; yy[i] = gy * gy; xy[i] = gx * gy;
            }
        BoxSum(xx, w, h); BoxSum(yy, w, h); BoxSum(xy, w, h);
        var response = new float[w * h];
        for (var i = 0; i < response.Length; i++)
        {
            var trace = xx[i] + yy[i];
            response[i] = xx[i] * yy[i] - xy[i] * xy[i] - 0.05f * trace * trace;
        }

        const int cellSize = 40;
        int cx = (w + cellSize - 1) / cellSize, cy = (h + cellSize - 1) / cellSize;
        var perCell = Math.Max(2, count * 2 / (cx * cy));
        var result = new List<(int X, int Y, float R)>();
        for (var j = 0; j < cy; j++)
            for (var i = 0; i < cx; i++)
            {
                var cell = new List<(int X, int Y, float R)>();
                for (var y = Math.Max(margin, j * cellSize); y < Math.Min(h - margin, (j + 1) * cellSize); y++)
                    for (var x = Math.Max(margin, i * cellSize); x < Math.Min(w - margin, (i + 1) * cellSize); x++)
                    {
                        var r = response[y * w + x];
                        if (r < MinCorner) continue;
                        var peak = true;
                        for (var dy = -2; dy <= 2 && peak; dy++)
                            for (var dx = -2; dx <= 2; dx++)
                                if (response[(y + dy) * w + x + dx] > r) { peak = false; break; }
                        if (peak) cell.Add((x, y, r));
                    }
                result.AddRange(cell.OrderByDescending(c => c.R).Take(perCell));
            }
        return result.OrderByDescending(c => c.R).Take(count).Select(c => (c.X, c.Y)).ToList();
    }

    private static void BoxSum(float[] a, int w, int h)
    {
        var tmp = new float[a.Length];
        for (var y = 0; y < h; y++)
            for (var x = 2; x < w - 2; x++)
            {
                var i = y * w + x;
                tmp[i] = a[i - 2] + a[i - 1] + a[i] + a[i + 1] + a[i + 2];
            }
        for (var y = 2; y < h - 2; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                a[i] = tmp[i - 2 * w] + tmp[i - w] + tmp[i] + tmp[i + w] + tmp[i + 2 * w];
            }
    }

    /// <summary>Yama tanımlayıcısı. angle: fotoğrafın şablona göre dönüklüğü (desen ters yönde döndürülerek örneklenir).</summary>
    private static Bits256 Describe(GrayImage img, int x, int y, double angle)
    {
        float cos = (float)Math.Cos(-angle), sin = (float)Math.Sin(-angle);
        Span<ulong> bits = stackalloc ulong[4];
        for (var i = 0; i < 256; i++)
        {
            var (ax, ay, bx, by) = Pattern[i];
            int px = x + (int)MathF.Round(cos * ax - sin * ay), py = y + (int)MathF.Round(sin * ax + cos * ay);
            int qx = x + (int)MathF.Round(cos * bx - sin * by), qy = y + (int)MathF.Round(sin * bx + cos * by);
            if (img[px, py] < img[qx, qy]) bits[i >> 6] |= 1UL << (i & 63);
        }
        return new Bits256(bits[0], bits[1], bits[2], bits[3]);
    }

    private static (float, float, float, float)[] BuildPattern()
    {
        var random = new Random(1736);
        (float X, float Y) Point()
        {
            while (true)
            {
                double u = 1 - random.NextDouble(), v = random.NextDouble();
                var r = Math.Sqrt(-2 * Math.Log(u)) * PatchRadius * 0.5;
                if (r > PatchRadius) continue;
                return ((float)(r * Math.Cos(2 * Math.PI * v)), (float)(r * Math.Sin(2 * Math.PI * v)));
            }
        }
        return Enumerable.Range(0, 256).Select(_ =>
        {
            var (a, b) = (Point(), Point());
            return (a.X, a.Y, b.X, b.Y);
        }).ToArray();
    }

    // ------------------------------------------------------------------ Görüntü yardımcıları

    /// <summary>Alan ortalamasıyla küçültme (ince çizgiler kaybolmaz).</summary>
    private static GrayImage Shrink(GrayImage img, double scale)
    {
        if (scale >= 0.999) return img;
        int w = Math.Max(1, (int)(img.Width * scale)), h = Math.Max(1, (int)(img.Height * scale));
        var pixels = new byte[w * h];
        var n = Math.Max(1, (int)Math.Ceiling(1 / scale));
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                double sum = 0;
                for (var j = 0; j < n; j++)
                    for (var i = 0; i < n; i++)
                        sum += img.SampleBilinear(Math.Min(img.Width - 1, (x + (i + 0.5) / n) / scale - 0.5 + 1e-9), Math.Min(img.Height - 1, (y + (j + 0.5) / n) / scale - 0.5 + 1e-9));
                pixels[y * w + x] = (byte)(sum / (n * n) + 0.5);
            }
        return new GrayImage(w, h, pixels);
    }

    /// <summary>3×3 kutu bulanıklığı iki kez: gürültü ve JPEG izleri tanımlayıcıyı bozmasın.</summary>
    private static GrayImage Blur(GrayImage img)
    {
        int w = img.Width, h = img.Height;
        var src = img.Pixels;
        for (var pass = 0; pass < 2; pass++)
        {
            var dst = (byte[])src.Clone();
            for (var y = 1; y < h - 1; y++)
                for (var x = 1; x < w - 1; x++)
                {
                    var i = y * w + x;
                    dst[i] = (byte)((src[i - w - 1] + src[i - w] + src[i - w + 1] + src[i - 1] + src[i] + src[i + 1]
                                   + src[i + w - 1] + src[i + w] + src[i + w + 1] + 4) / 9);
                }
            src = dst;
        }
        return new GrayImage(w, h, src);
    }
}

using SkiaSharp;

namespace OptikSinav.Omr.PhotoPaper;

/// <summary>
/// Harf örnekleri: yaygın yazı tiplerinde çizilmiş harfler ve sayfanın kendisinden öğrenilenler. Karşılaştırma, harfin
/// aynı boyuta getirilmiş görüntüleri arasındaki benzerliktir (1 = aynı).
/// </summary>
internal sealed class GlyphSamples
{
    private const int Size = 24;
    private const string Others = "FGHIJKLMNOPQRSTUVWXYZ0123456789fghijklmnopqrstuvwxyz?&/()";
    private static readonly string[] Fonts = ["Arial", "Calibri", "Times New Roman", "Cambria", "Verdana", "Tahoma"];

    /// <param name="Letter">'A'-'E' şık harfleri; diğer karakterler kendileri.</param>
    /// <param name="Merged">Harf, yanındaki ")" veya "." ile bitişik basılmış.</param>
    public sealed record Sample(char Letter, bool Lower, bool Merged, double Aspect, float[] Shape);

    private readonly IReadOnlyList<Sample> _samples;

    private GlyphSamples(IReadOnlyList<Sample> samples) => _samples = samples;

    public static GlyphSamples Shared { get; } = Build();

    public GlyphSamples With(IEnumerable<Sample> more) => new([.. _samples, .. more]);

    /// <summary>En çok benzeyen karakter; hiçbiri benzemiyorsa boşluk.</summary>
    public (char Char, double Score) Read(GrayImage image, int x, int y, int w, int h)
    {
        var shape = Normalize(image, x, y, w, h);
        var aspect = (double)w / h;
        var best = (' ', 0.5);
        foreach (var s in _samples)
            if (!s.Merged && Similar(aspect, s.Aspect) && Dot(shape, s.Shape) is var d && d > best.Item2) best = (s.Letter, d);
        return best;
    }

    /// <summary>Belli bir karaktere benzerlik.</summary>
    public double Likeness(GrayImage image, int x, int y, int w, int h, char character)
    {
        var shape = Normalize(image, x, y, w, h);
        return _samples.Where(s => s.Letter == character && Similar((double)w / h, s.Aspect)).Select(s => Dot(shape, s.Shape)).DefaultIfEmpty(0).Max();
    }

    /// <summary>A-E harflerine ve onların dışındaki karakterlere benzerlik.</summary>
    public (double[] Letters, bool[] Lower, double Other) Compare(GrayImage image, int x, int y, int w, int h, bool merged)
    {
        var shape = Normalize(image, x, y, w, h);
        var aspect = (double)w / h;
        var (letters, lower, other) = (new double[5], new bool[5], 0.0);
        foreach (var s in _samples)
        {
            var isOption = s.Letter is >= 'A' and <= 'E';
            if (isOption && s.Merged != merged || !Similar(aspect, s.Aspect)) continue;
            var d = Dot(shape, s.Shape);
            if (!isOption || s.Merged != merged) other = Math.Max(other, d);
            else if (d > letters[s.Letter - 'A']) (letters[s.Letter - 'A'], lower[s.Letter - 'A']) = (d, s.Lower);
        }
        return (letters, lower, other);
    }

    /// <summary>Rakamlara (0-9) ve diğer karakterlere benzerlik.</summary>
    public (double[] Digits, double Other) CompareDigits(GrayImage image, int x, int y, int w, int h)
    {
        var shape = Normalize(image, x, y, w, h);
        var aspect = (double)w / h;
        var (digits, other) = (new double[10], 0.0);
        foreach (var s in _samples)
        {
            if (s.Merged || !Similar(aspect, s.Aspect)) continue;
            var d = Dot(shape, s.Shape);
            if (char.IsAsciiDigit(s.Letter)) digits[s.Letter - '0'] = Math.Max(digits[s.Letter - '0'], d);
            else other = Math.Max(other, d);
        }
        return (digits, other);
    }

    private static bool Similar(double a, double b) => a / b is > 0.72 and < 1.4;

    /// <summary>Görüntünün bir bölümü, ortalaması 0 ve uzunluğu 1 olacak biçimde (ışık farkından etkilenmez).</summary>
    public static float[] Normalize(GrayImage image, int x0, int y0, int w, int h) => Normalize((x, y) => 255 - image[x0 + x, y0 + y], w, h);

    private static float[] Normalize(Func<int, int, int> at, int w, int h)
    {
        var v = new float[Size * Size];
        for (var j = 0; j < Size; j++)
            for (var i = 0; i < Size; i++)
            {
                double fx = Math.Clamp((i + 0.5) / Size * w - 0.5, 0, w - 1), fy = Math.Clamp((j + 0.5) / Size * h - 0.5, 0, h - 1);
                int ax = (int)fx, ay = (int)fy, bx = Math.Min(w - 1, ax + 1), by = Math.Min(h - 1, ay + 1);
                double tx = fx - ax, ty = fy - ay;
                v[j * Size + i] = (float)((at(ax, ay) * (1 - tx) + at(bx, ay) * tx) * (1 - ty) + (at(ax, by) * (1 - tx) + at(bx, by) * tx) * ty);
            }
        var mean = v.Average();
        var length = Math.Sqrt(v.Sum(a => (a - mean) * (a - mean))) + 1e-6;
        for (var i = 0; i < v.Length; i++) v[i] = (float)((v[i] - mean) / length);
        return v;
    }

    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    private static GlyphSamples Build()
    {
        var samples = new List<Sample>();
        foreach (var family in Fonts)
            foreach (var style in new[] { SKFontStyle.Normal, SKFontStyle.Bold })
            {
                using var typeface = SKTypeface.FromFamilyName(family, style) ?? SKTypeface.Default;
                foreach (var soft in new[] { false, true }) // netliği kaçmış fotoğraflar için yumuşatılmış örnekler
                {
                    foreach (var letter in "ABCDE")
                    {
                        Add(typeface, letter.ToString(), letter, false, false, soft);
                        Add(typeface, letter + ")", letter, false, true, soft);
                        Add(typeface, letter + ".", letter, false, true, soft);
                        Add(typeface, char.ToLowerInvariant(letter).ToString(), letter, true, false, soft);
                        Add(typeface, char.ToLowerInvariant(letter) + ")", letter, true, true, soft);
                    }
                    foreach (var other in Others) Add(typeface, other.ToString(), other, false, false, soft);
                }
            }
        return new GlyphSamples(samples);

        void Add(SKTypeface typeface, string text, char letter, bool lower, bool merged, bool soft)
        {
            using var font = new SKFont(typeface, 60);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true, ImageFilter = soft ? SKImageFilter.CreateBlur(3, 3) : null };
            font.MeasureText(text, out var bounds);
            int w = (int)Math.Ceiling(bounds.Width) + 2, h = (int)Math.Ceiling(bounds.Height) + 2;
            if (w < 4 || h < 4) return;
            using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawText(text, 1 - bounds.Left, 1 - bounds.Top, SKTextAlign.Left, font, paint);
            }
            var pixels = bitmap.Pixels;
            samples.Add(new Sample(letter, lower, merged, (w - 2.0) / (h - 2), Normalize((x, y) => 255 - pixels[(y + 1) * w + x + 1].Red, w - 2, h - 2)));
        }
    }
}

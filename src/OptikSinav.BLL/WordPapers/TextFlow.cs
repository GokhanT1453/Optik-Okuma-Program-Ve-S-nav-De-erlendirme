using System.Collections.Concurrent;
using System.Text;
using SkiaSharp;

namespace OptikSinav.BLL.WordPapers;

/// <summary>Kâğıda çizilecek bir satır: yüksekliği ve sol üst köşesi verildiğinde çizimi (mm).</summary>
internal sealed record FlowRow(float Height, Action<SKCanvas, float, float> Draw);

/// <summary>Biçimli yazıyı verilen genişliğe satırlara böler: kalın, italik, altı çizili, üst/alt simge, resim ve tablo.</summary>
internal sealed class TextFlow(float size, Func<string, SKImage?> images)
{
    private const float LineHeight = 1.3f, Baseline = 0.98f, MaxImageHeight = 110, CellPadding = 1;
    private static readonly SKColor Ink = new(17, 17, 17);
    private static readonly ConcurrentDictionary<(bool Bold, bool Italic), SKTypeface> Faces = new();
    private static readonly ConcurrentDictionary<(int Rune, bool Bold, bool Italic), SKTypeface?> Fallbacks = new();

    /// <summary>Bölünemeyen parça: tek biçimli yazı veya resim.</summary>
    private sealed record Atom(string Text, SKTypeface? Face, float Size, float Rise, bool Underline, float Width, float Height, SKImage? Image)
    {
        public bool IsSpace => Image is null && string.IsNullOrWhiteSpace(Text);
    }

    public float Line => size * LineHeight;

    /// <summary>Hiç bölünmeden kapladığı genişlik.</summary>
    public float Measure(RichText text) => Atoms(text, float.MaxValue).Sum(a => a.Width);

    public List<FlowRow> Flow(RichText text, float width)
    {
        var rows = new List<FlowRow>();
        var line = new List<Atom>();
        float used = 0;

        void Close()
        {
            while (line is [.., { IsSpace: true } last]) { line.RemoveAt(line.Count - 1); used -= last.Width; }
            var atoms = line;
            var picture = atoms.Where(a => a.Image is not null).Select(a => a.Height).DefaultIfEmpty(0).Max();
            var baseline = Math.Max(size * Baseline, picture + 0.3f);
            rows.Add(new FlowRow(baseline + size * (LineHeight - Baseline), (canvas, x, y) => DrawLine(canvas, atoms, x, y + baseline)));
            (line, used) = ([], 0);
        }

        foreach (var word in Words(Atoms(text, width)))
        {
            var needed = word.Sum(a => a.Width);
            if (word[0].IsSpace)
            {
                if (line.Count > 0) { line.AddRange(word); used += needed; }
                continue;
            }
            if (line.Count > 0 && used + needed > width + 0.01f) Close();
            foreach (var atom in needed <= width + 0.01f ? word : word.SelectMany(Break))
            {
                if (line.Count > 0 && used + atom.Width > width + 0.01f) Close();
                line.Add(atom);
                used += atom.Width;
            }
        }
        if (line.Count > 0 || rows.Count == 0) Close();
        return rows;
    }

    /// <summary>Satır satır tablo. Sütunlar içeriği kadar; sığmıyorsa içeriğiyle orantılı daralır.</summary>
    public List<FlowRow> Table(List<List<List<RichText>>> table, float width)
    {
        var columns = table.Max(r => r.Count);
        var natural = Enumerable.Range(0, columns).Select(c => Math.Max(5, table.Where(r => c < r.Count).SelectMany(r => r[c]).Select(Measure).DefaultIfEmpty(0).Max() + 2 * CellPadding + 0.2f)).ToArray();
        var total = natural.Sum();
        if (total > width)
        {
            // Dar sütunlar olduğu gibi kalır; kalan yer geniş sütunlara paylaştırılır.
            var fair = width / columns;
            var narrow = natural.Where(w => w <= fair).Sum();
            var wide = natural.Where(w => w > fair).Sum();
            natural = [.. natural.Select(w => w <= fair ? w : w * (width - narrow) / wide)];
        }

        return [.. table.Select(row =>
        {
            var cells = natural.Select((w, c) => c < row.Count ? row[c].SelectMany(t => Flow(t, w - 2 * CellPadding)).ToList() : []).ToList();
            var height = Math.Max(Line, cells.Max(c => c.Sum(l => l.Height))) + 1;
            return new FlowRow(height, (canvas, x, y) =>
            {
                using var border = new SKPaint { Color = new SKColor(60, 60, 60), Style = SKPaintStyle.Stroke, StrokeWidth = 0.2f, IsAntialias = true };
                for (var c = 0; c < columns; c++)
                {
                    canvas.DrawRect(x, y, natural[c], height, border);
                    var at = y + 0.5f;
                    foreach (var line in cells[c]) { line.Draw(canvas, x + CellPadding, at); at += line.Height; }
                    x += natural[c];
                }
            });
        })];
    }

    private void DrawLine(SKCanvas canvas, List<Atom> atoms, float x, float baseline)
    {
        using var ink = new SKPaint { Color = Ink, IsAntialias = true };
        foreach (var a in atoms)
        {
            if (a.Image is { } image)
                canvas.DrawImage(image, SKRect.Create(x + 0.2f, baseline - a.Height, a.Width - 0.4f, a.Height), new SKSamplingOptions(SKCubicResampler.Mitchell), ink);
            else
            {
                using var font = Font(a.Face!, a.Size);
                canvas.DrawText(a.Text, x, baseline - a.Rise, SKTextAlign.Left, font, ink);
                if (a.Underline) canvas.DrawRect(x, baseline + size * 0.1f, a.Width, size * 0.055f, ink);
            }
            x += a.Width;
        }
    }

    // ------------------------------------------------------------------ Parçalar

    private IEnumerable<Atom> Atoms(RichText text, float width)
    {
        foreach (var run in text.Runs)
        {
            if (run.Image is not null)
            {
                if (images(run.Image) is not { } image) continue;
                var scale = Math.Min(1, Math.Min((width - 0.4f) / (float)run.W, MaxImageHeight / (float)run.H));
                yield return new Atom("", null, 0, 0, false, (float)run.W * scale + 0.4f, (float)run.H * scale, image);
                continue;
            }
            var (at, rise) = run.Script switch { "sup" => (size * 0.66f, size * 0.34f), "sub" => (size * 0.66f, -size * 0.14f), _ => (size, 0f) };
            foreach (var part in Parts(run.Text))
            {
                if (char.IsWhiteSpace(part[0]))
                {
                    yield return Piece(" ", Face(run.Bold, run.Italic), run, at, rise);
                    continue;
                }
                // Yazı tipinde olmayan karakter (∑, ⇒, 日 …) onu içeren başka bir yazı tipiyle basılır.
                var piece = new StringBuilder();
                SKTypeface? face = null;
                foreach (var rune in part.EnumerateRunes())
                {
                    var own = FaceOf(rune, run.Bold, run.Italic);
                    if (face is not null && own != face) { yield return Piece(piece.ToString(), face, run, at, rise); piece.Clear(); }
                    face = own;
                    piece.Append(rune);
                }
                yield return Piece(piece.ToString(), face!, run, at, rise);
            }
        }
    }

    private static Atom Piece(string text, SKTypeface face, PaperRun run, float size, float rise)
    {
        using var font = Font(face, size);
        return new Atom(text, face, size, rise, run.Underline, font.MeasureText(text), 0, null);
    }

    /// <summary>Boşluklar ve aradaki kelimeler; art arda boşluk tek boşluktur.</summary>
    private static IEnumerable<string> Parts(string text)
    {
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
            if (i == text.Length || char.IsWhiteSpace(text[i]) != char.IsWhiteSpace(text[start])) { yield return text[start..i]; start = i; }
    }

    /// <summary>Aralarında boşluk olmayan parçalar bir kelimedir ("H" + alt simge "2" + "O").</summary>
    private static IEnumerable<List<Atom>> Words(IEnumerable<Atom> atoms)
    {
        List<Atom> word = [];
        foreach (var atom in atoms)
        {
            if (word.Count > 0 && word[0].IsSpace != atom.IsSpace) { yield return word; word = []; }
            if (atom.IsSpace && word.Count > 0) continue;
            word.Add(atom);
        }
        if (word.Count > 0) yield return word;
    }

    /// <summary>Satıra sığmayan kelimeyi harflerine ayırır.</summary>
    private static IEnumerable<Atom> Break(Atom atom)
    {
        if (atom.Image is not null) { yield return atom; yield break; }
        using var font = Font(atom.Face!, atom.Size);
        foreach (var rune in atom.Text.EnumerateRunes()) yield return atom with { Text = rune.ToString(), Width = font.MeasureText(rune.ToString()) };
    }

    // ------------------------------------------------------------------ Yazı tipleri

    /// <summary>Ölçüler çözünürlüğe bağlı değildir: ekrandaki görüntü ile PDF aynı yerde satır sonu yapar.</summary>
    private static SKFont Font(SKTypeface face, float size) => new(face, size) { Subpixel = true, LinearMetrics = true, Hinting = SKFontHinting.None };

    private static SKFontStyle Style(bool bold, bool italic) => bold ? italic ? SKFontStyle.BoldItalic : SKFontStyle.Bold : italic ? SKFontStyle.Italic : SKFontStyle.Normal;

    private static SKTypeface Face(bool bold, bool italic) =>
        Faces.GetOrAdd((bold, italic), k => SKTypeface.FromFamilyName("Arial", Style(k.Bold, k.Italic)) ?? SKTypeface.Default);

    private static SKTypeface FaceOf(Rune rune, bool bold, bool italic)
    {
        var face = Face(bold, italic);
        if (rune.Value < 0x180 || face.ContainsGlyph(rune.Value)) return face;
        return Fallbacks.GetOrAdd((rune.Value, bold, italic), k => SKFontManager.Default.MatchCharacter("Arial", Style(k.Bold, k.Italic), null, k.Rune)) ?? face;
    }
}

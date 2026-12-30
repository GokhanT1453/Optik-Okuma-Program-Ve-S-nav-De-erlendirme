using OptikSinav.Omr;
using OptikSinav.Omr.Templates;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>
/// Sistemin bilmediği iki "yabancı" optik form (kayıtlı şablon testleri için):
///  • Pembe: yayınevi deneme formu gibi; pembe baskı, köşe işareti yok, oval yuvarlakların içinde harf,
///    2 blok × 25 soru (A-E yan yana), 8 haneli numara (rakamlar alt alta).
///  • Siyah: okul formu gibi; köşelerde kare, dikdörtgen kutucuklar içinde harf, şıklar ALT ALTA (her soru bir sütun),
///    2 sıra × 15 soru (A-D), 6 haneli numara (rakamlar yan yana).
/// </summary>
public static class ForeignForms
{
    public enum Kind { Pink, Black }

    private static readonly SKColor Pink = new(232, 110, 155);

    // --- Pembe form geometrisi (mm)
    private const double PinkQx0 = 30, PinkQPitchX = 7, PinkQy0 = 100, PinkQPitchY = 7, PinkBlockDx = 90;
    private const double PinkNx0 = 146, PinkNPitchX = 6, PinkNy0 = 30, PinkNPitchY = 5.5;
    private const double PinkRx = 2.6, PinkRy = 1.8;

    // --- Siyah form geometrisi (mm)
    private const double BlackQx0 = 30, BlackQPitchX = 10.5, BlackQy0 = 120, BlackQPitchY = 6.5, BlackRowDy = 50;
    private const double BlackNx0 = 60, BlackNPitchX = 8, BlackNy0 = 50, BlackNPitchY = 7;
    private const double BlackBw = 5, BlackBh = 4;
    public static readonly PointMm[] BlackMarkers = [new(12, 12), new(198, 12), new(198, 285), new(12, 285)];

    public static (double X, double Y) AnswerCenter(Kind kind, int question, int option) => kind == Kind.Pink
        ? (PinkQx0 + (question - 1) / 25 * PinkBlockDx + option * PinkQPitchX, PinkQy0 + (question - 1) % 25 * PinkQPitchY)
        : (BlackQx0 + (question - 1) % 15 * BlackQPitchX, BlackQy0 + (question - 1) / 15 * BlackRowDy + option * BlackQPitchY);

    public static (double X, double Y) DigitCenter(Kind kind, int position, int digit) => kind == Kind.Pink
        ? (PinkNx0 + position * PinkNPitchX, PinkNy0 + digit * PinkNPitchY)
        : (BlackNx0 + digit * BlackNPitchX, BlackNy0 + position * BlackNPitchY);

    /// <summary>Kitapçık türü kutuları (yalnızca istenirse basılır): A, B, C, D yan yana.</summary>
    public static (double X, double Y) BookletCenter(Kind kind, int booklet) => kind == Kind.Pink ? (35 + booklet * 8, 60) : (148 + booklet * 9, 62);

    public static int Questions(Kind kind) => kind == Kind.Pink ? 50 : 30;
    public static int Options(Kind kind) => kind == Kind.Pink ? 5 : 4;
    public static int Digits(Kind kind) => kind == Kind.Pink ? 8 : 6;

    /// <summary>Formu çizer (150 dpi). answers: soru sırasıyla harf ya da '-'; number: rakamlar; booklet: işaretli türler ("" = alan basılı ama boş).</summary>
    public static SKBitmap Render(Kind kind, string? answers = null, string? number = null, int dpi = 150, string? booklet = null, int booklets = 4)
    {
        var scale = dpi / 25.4f;
        var bmp = new SKBitmap((int)(210 * scale), (int)(297 * scale));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);

        var ink = kind == Kind.Pink ? Pink : SKColors.Black;
        using var stroke = new SKPaint { Color = ink, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.3f };
        using var fill = new SKPaint { Color = ink, IsAntialias = true };
        var tf = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
        var bold = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var title = new SKFont(bold, 6);
        using var small = new SKFont(tf, 2.4f);
        using var tiny = new SKFont(tf, 1.9f);

        if (kind == Kind.Pink)
        {
            canvas.DrawText("DENEME SINAVI CEVAP KÂĞIDI", 15, 14, SKTextAlign.Left, title, fill);
            canvas.DrawText("ADI SOYADI", 15, 22, SKTextAlign.Left, small, fill);
            canvas.DrawRect(15, 24, 115, 12, stroke);
            canvas.DrawText("ÖĞRENCİ NO", (float)PinkNx0 - 3, 24, SKTextAlign.Left, small, fill);
            for (var p = 0; p < 8; p++)
                for (var d = 0; d < 10; d++)
                {
                    var (x, y) = DigitCenter(kind, p, d);
                    canvas.DrawOval((float)x, (float)y, 2.1f, 1.6f, stroke);
                    canvas.DrawText(d.ToString(), (float)x, (float)y + 0.7f, SKTextAlign.Center, tiny, fill);
                }
            for (var q = 1; q <= 50; q++)
            {
                var (x0, y0) = AnswerCenter(kind, q, 0);
                canvas.DrawText(q.ToString(), (float)x0 - 6, (float)y0 + 0.9f, SKTextAlign.Right, small, fill);
                for (var o = 0; o < 5; o++)
                {
                    var (x, y) = AnswerCenter(kind, q, o);
                    canvas.DrawOval((float)x, (float)y, (float)PinkRx, (float)PinkRy, stroke);
                    canvas.DrawText("ABCDE"[o].ToString(), (float)x, (float)y + 0.7f, SKTextAlign.Center, tiny, fill);
                }
            }
            canvas.DrawText("Yayınevi Deneme Optiği · Kurşun kalem kullanınız", 105, 285, SKTextAlign.Center, small, fill);
        }
        else
        {
            foreach (var m in BlackMarkers) canvas.DrawRect((float)m.X - 3.5f, (float)m.Y - 3.5f, 7, 7, fill);
            canvas.DrawText("OKUL SINAV FORMU", 105, 25, SKTextAlign.Center, title, fill);
            canvas.DrawText("Numara", 20, (float)BlackNy0 + 1, SKTextAlign.Left, small, fill);
            for (var p = 0; p < 6; p++)
                for (var d = 0; d < 10; d++)
                {
                    var (x, y) = DigitCenter(kind, p, d);
                    canvas.DrawRect((float)(x - BlackBw / 2), (float)(y - BlackBh / 2), (float)BlackBw, (float)BlackBh, stroke);
                    canvas.DrawText(d.ToString(), (float)x, (float)y + 0.7f, SKTextAlign.Center, tiny, fill);
                }
            for (var q = 1; q <= 30; q++)
            {
                var (x0, y0) = AnswerCenter(kind, q, 0);
                canvas.DrawText(q.ToString(), (float)x0, (float)y0 - 4, SKTextAlign.Center, small, fill);
                for (var o = 0; o < 4; o++)
                {
                    var (x, y) = AnswerCenter(kind, q, o);
                    canvas.DrawRect((float)(x - BlackBw / 2), (float)(y - BlackBh / 2), (float)BlackBw, (float)BlackBh, stroke);
                    canvas.DrawText("ABCD"[o].ToString(), (float)x, (float)y + 0.7f, SKTextAlign.Center, tiny, fill);
                }
            }
        }

        // Kurşun kalem işaretleri
        using var pencil = new SKPaint { Color = new SKColor(70, 70, 75), IsAntialias = true };
        if (booklet is not null)
            for (var i = 0; i < booklets; i++)
            {
                var (x, y) = BookletCenter(kind, i);
                var letter = (char)('A' + i);
                if (kind == Kind.Pink) canvas.DrawOval((float)x, (float)y, (float)PinkRx, (float)PinkRy, stroke);
                else canvas.DrawRect((float)(x - BlackBw / 2), (float)(y - BlackBh / 2), (float)BlackBw, (float)BlackBh, stroke);
                canvas.DrawText(letter.ToString(), (float)x, (float)y + 0.7f, SKTextAlign.Center, tiny, fill);
                if (!booklet.Contains(letter)) continue;
                if (kind == Kind.Pink) canvas.DrawOval((float)x, (float)y, 2.3f, 1.6f, pencil);
                else canvas.DrawRect((float)(x - 2.2), (float)(y - 1.7), 4.4f, 3.4f, pencil);
            }
        if (answers is not null)
            for (var q = 1; q <= Math.Min(answers.Length, Questions(kind)); q++)
            {
                var c = answers[q - 1];
                foreach (var o in c == '*' ? [0, 1] : c is >= 'A' and <= 'E' ? new[] { c - 'A' } : [])
                {
                    var (x, y) = AnswerCenter(kind, q, o);
                    if (kind == Kind.Pink) canvas.DrawOval((float)x, (float)y, 2.3f, 1.6f, pencil);
                    else canvas.DrawRect((float)(x - 2.2), (float)(y - 1.7), 4.4f, 3.4f, pencil);
                }
            }
        if (number is not null)
            for (var p = 0; p < Math.Min(number.Length, Digits(kind)); p++)
            {
                if (!char.IsDigit(number[p])) continue;
                var (x, y) = DigitCenter(kind, p, number[p] - '0');
                if (kind == Kind.Pink) canvas.DrawOval((float)x, (float)y, 1.9f, 1.4f, pencil);
                else canvas.DrawRect((float)(x - 2.2), (float)(y - 1.7), 4.4f, 3.4f, pencil);
            }
        return bmp;
    }

    /// <summary>
    /// Şablon alanlarını formun bilinen geometrisinden, şablon koordinatına çevirerek tanımlar. Gerçek kullanımda bunu
    /// kullanıcı düzenleyicide fareyle çizer; burada bilerek <paramref name="sloppyMm"/> kadar kaydırılır ki
    /// basılı yuvarlaklara oturtma da sınansın.
    /// </summary>
    public static void DefineRegions(OmrTemplate t, Kind kind, double sloppyMm = 2, int booklets = 0)
    {
        Func<double, double, PointMm> toT;
        if (t.Anchor == AnchorMode.PaperCorners)
        {
            double sx = t.Width / 210.0, sy = t.Height / 297.0;
            toT = (x, y) => new PointMm(x * sx, y * sy);
        }
        else
        {
            var m = BlackMarkers;
            double sx = (t.Anchors[1].X - t.Anchors[0].X) / (m[1].X - m[0].X);
            double sy = (t.Anchors[3].Y - t.Anchors[0].Y) / (m[3].Y - m[0].Y);
            toT = (x, y) => new PointMm(t.Anchors[0].X + (x - m[0].X) * sx, t.Anchors[0].Y + (y - m[0].Y) * sy);
        }

        TemplateRegion Grid(RegionType type, (double X, double Y) first, (double X, double Y) last, int rows, int cols, bool across, int firstQ = 1)
        {
            double cellW = cols > 1 ? (last.X - first.X) / (cols - 1) : 6, cellH = rows > 1 ? (last.Y - first.Y) / (rows - 1) : 6;
            var a = toT(first.X - cellW / 2 + sloppyMm, first.Y - cellH / 2 + sloppyMm * 0.6);
            var b = toT(last.X + cellW / 2 + sloppyMm, last.Y + cellH / 2 + sloppyMm * 0.6);
            return new TemplateRegion { Type = type, X = a.X, Y = a.Y, W = b.X - a.X, H = b.Y - a.Y, Rows = rows, Columns = cols, ChoicesAcross = across, FirstQuestion = firstQ };
        }

        t.Regions.Clear();
        if (booklets > 0)
            t.Regions.Add(Grid(RegionType.Booklet, BookletCenter(kind, 0), BookletCenter(kind, booklets - 1), 1, booklets, true));
        if (kind == Kind.Pink)
        {
            t.Regions.Add(Grid(RegionType.Answers, AnswerCenter(kind, 1, 0), AnswerCenter(kind, 25, 4), 25, 5, true, 1));
            t.Regions.Add(Grid(RegionType.Answers, AnswerCenter(kind, 26, 0), AnswerCenter(kind, 50, 4), 25, 5, true, 26));
            t.Regions.Add(Grid(RegionType.StudentNumber, DigitCenter(kind, 0, 0), DigitCenter(kind, 7, 9), 10, 8, false));
            var n0 = toT(15, 24); var n1 = toT(130, 36);
            t.Regions.Add(new TemplateRegion { Type = RegionType.Name, X = n0.X, Y = n0.Y, W = n1.X - n0.X, H = n1.Y - n0.Y });
        }
        else
        {
            t.Regions.Add(Grid(RegionType.Answers, AnswerCenter(kind, 1, 0), AnswerCenter(kind, 15, 3), 4, 15, false, 1));
            t.Regions.Add(Grid(RegionType.Answers, AnswerCenter(kind, 16, 0), AnswerCenter(kind, 30, 3), 4, 15, false, 16));
            t.Regions.Add(Grid(RegionType.StudentNumber, DigitCenter(kind, 0, 0), DigitCenter(kind, 5, 9), 6, 10, true));
        }
    }
}

using SkiaSharp;

namespace OptikSinav.Omr;

/// <summary>Kâğıdın başlığı ve QR koddaki bilgiler. Revision, soruların hangi halinin basıldığını gösterir.</summary>
/// <param name="Institution">Üst satır: üniversite ve bölüm.</param>
/// <param name="Exam">Alt satır: ders ve sınav.</param>
public sealed record QuestionSheetHeader(string Institution, string Exam, int ExamId, string Revision = "0");

/// <summary>
/// Doldurulmuş örnek ve sınama kâğıtları için. Cevap karakterleri <see cref="FormFill"/> ile aynıdır: A-E, '-' boş, '*' iki işaret,
/// '?' yarım işaret.
/// </summary>
public sealed record QuestionSheetFill(string Answers, string? StudentNumber = null, string? Name = null, string? Section = null, byte Pencil = 34);

/// <summary>Soruların üstündeki optik bölümü çizer (mm biriminde; çağıran tuval ölçeğini ayarlar).</summary>
public static class QuestionSheetRenderer
{
    internal const float LetterSize = 2.4f;

    private static readonly SKColor Handwriting = new(27, 63, 139);

    /// <param name="optionCounts">Soru başına şık sayısı; uzunluğu soru sayısıdır.</param>
    public static void Draw(SKCanvas canvas, QuestionSheetHeader header, IReadOnlyList<int> optionCounts, QuestionSheetFill? fill = null)
    {
        var layout = new QuestionSheetLayout(optionCounts.Count);
        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var ink = new SKPaint { Color = new SKColor(17, 17, 17), IsAntialias = true };
        using var frame = Stroke(new SKColor(153, 153, 153), 0.3f);
        using var line = Stroke(new SKColor(119, 119, 119), 0.3f);
        var (regular, bold) = Typefaces();

        void Text(string text, double x, double y, float size, SKTextAlign align = SKTextAlign.Left, bool isBold = false)
        {
            using var font = new SKFont(isBold ? bold : regular, size) { Subpixel = true };
            canvas.DrawText(text, (float)x, (float)y, align, font, ink);
        }

        foreach (var c in FreeformLayout.MarkerCenters) Square(canvas, c, FreeformLayout.MarkerSize, black);
        Square(canvas, FreeformLayout.OrientationMark, FreeformLayout.OrientationMarkSize, black);
        FrameRenderer.DrawQr(canvas, QuestionSheetLayout.QrRect, SheetQr.ForQuestionSheet(header.ExamId, optionCounts.Count, header.Revision).Encode());

        Title(header.Institution, 14, bold);
        Title(header.Exam, 20, regular);
        void Title(string text, float y, SKTypeface face)
        {
            // Uzun ad önce küçülür, yine sığmazsa sonu kısaltılır; sağdaki QR koda değmez.
            const float maxWidth = 140, normal = 4, smallest = 2.6f;
            using var font = new SKFont(face, normal) { Subpixel = true };
            font.Size = Math.Clamp(normal * maxWidth / Math.Max(1, font.MeasureText(text)), smallest, normal);
            while (text.Length > 10 && font.MeasureText(text) > maxWidth) text = text[..^2].TrimEnd() + "…";
            canvas.DrawText(text, 105, y, SKTextAlign.Center, font, ink);
        }

        Text("Ad soyad", 14, 32, 3.5f);
        Text("Şube", 108, 32, 3.5f);
        Text("Tarih", 137, 32, 3.5f);
        foreach (var (from, to) in new[] { (31f, 104f), (118f, 134f), (146f, 172f) }) canvas.DrawLine(from, 33, to, 33, line);

        var box = layout.Frame;
        canvas.DrawRect((float)box.X, (float)box.Y, (float)box.Width, (float)box.Height, frame);
        Text("Öğrenci numarası", 16, 41, 3.4f);
        Text("Cevaplar", 78, 41, 3.4f);

        using (var boxStroke = Stroke(new SKColor(119, 119, 119), 0.25f))
            for (var c = 0; c < QuestionSheetLayout.NumberColumns; c++)
            {
                var w = QuestionSheetLayout.NumberWriteBox;
                canvas.DrawRect((float)(w.X + c * QuestionSheetLayout.NumberPitch), (float)w.Y, (float)QuestionSheetLayout.NumberPitch, (float)w.Height, boxStroke);
                for (var d = 0; d < 10; d++) Bubble(QuestionSheetLayout.NumberBubble(c, d), (char)('0' + d));
            }
        for (var q = 0; q < optionCounts.Count; q++)
        {
            Text((q + 1).ToString(), layout.NumberLabelRight(q), layout.AnswerBubble(q, 0).Y + 1.1, 3.2f, SKTextAlign.Right, isBold: true);
            for (var o = 0; o < optionCounts[q]; o++) Bubble(layout.AnswerBubble(q, o), (char)('A' + o));
        }

        void Bubble(PointMm p, char letter)
        {
            using var stroke = Stroke(new SKColor(85, 85, 85), 0.25f);
            canvas.DrawCircle((float)p.X, (float)p.Y, (float)QuestionSheetLayout.BubbleRadius, stroke);
            DrawLetter(canvas, regular, letter, (float)p.X, (float)p.Y, new SKColor(102, 102, 102));
        }

        if (fill is not null) DrawFill(canvas, layout, optionCounts, fill);
    }

    /// <summary>Yalnızca üst kısmı olan A4 sayfa (Word belgesinin ilk sayfasındaki resim ve sınamalar için).</summary>
    public static SKBitmap RenderBitmap(QuestionSheetHeader header, IReadOnlyList<int> optionCounts, QuestionSheetFill? fill = null, int dpi = 150)
    {
        var scale = dpi / 25.4f;
        var bitmap = new SKBitmap((int)Math.Round(FreeformLayout.PageWidth * scale), (int)Math.Round(FreeformLayout.PageHeight * scale));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);
        Draw(canvas, header, optionCounts, fill);
        return bitmap;
    }

    internal static (SKTypeface Regular, SKTypeface Bold) Typefaces() =>
        // Yazı tipleri Skia tarafından paylaşılır; dispose edilmez.
        (SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default, SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold) ?? SKTypeface.Default);

    /// <summary>Yuvarlağın ortasına harf veya rakam. Okuyucu, boş yuvarlağın koyuluğunu aynı çizimden hesaplar.</summary>
    internal static void DrawLetter(SKCanvas canvas, SKTypeface face, char letter, float x, float y, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        using var font = new SKFont(face, LetterSize) { Subpixel = true };
        canvas.DrawText(letter.ToString(), x, y + 0.85f, SKTextAlign.Center, font, paint);
    }

    private static void DrawFill(SKCanvas canvas, QuestionSheetLayout layout, IReadOnlyList<int> optionCounts, QuestionSheetFill fill)
    {
        using var pencil = new SKPaint { Color = new SKColor(fill.Pencil, fill.Pencil, fill.Pencil), IsAntialias = true };
        using var pen = new SKPaint { Color = Handwriting, IsAntialias = true };
        var hand = SKTypeface.FromFamilyName("Comic Sans MS") ?? SKTypeface.Default;

        void Mark(PointMm p, double scale = 1) => canvas.DrawCircle((float)p.X, (float)p.Y, (float)(QuestionSheetLayout.BubbleRadius * scale), pencil);
        void Write(string text, double x, double y, float size, SKTextAlign align)
        {
            using var font = new SKFont(hand, size) { Subpixel = true };
            canvas.DrawText(text, (float)x, (float)y, align, font, pen);
        }

        if (fill.Name is not null) Write(fill.Name, 35, 31.6, 5, SKTextAlign.Left);
        if (fill.Section is not null) Write(fill.Section, 121, 31.6, 5, SKTextAlign.Left);
        for (var c = 0; c < Math.Min(fill.StudentNumber?.Length ?? 0, QuestionSheetLayout.NumberColumns); c++)
        {
            var digit = fill.StudentNumber![c];
            if (!char.IsAsciiDigit(digit)) continue;
            Write(digit.ToString(), QuestionSheetLayout.NumberBubble(c, 0).X, 47.3, 4.6f, SKTextAlign.Center);
            Mark(QuestionSheetLayout.NumberBubble(c, digit - '0'));
        }
        for (var q = 0; q < Math.Min(fill.Answers.Length, layout.QuestionCount); q++)
            switch (fill.Answers[q])
            {
                case var c and >= 'A' and <= 'E' when c - 'A' < optionCounts[q]: Mark(layout.AnswerBubble(q, c - 'A')); break;
                case '*': Mark(layout.AnswerBubble(q, 0)); Mark(layout.AnswerBubble(q, 1)); break;
                case '?': Mark(layout.AnswerBubble(q, 1), 0.45); break;
            }
    }

    private static SKPaint Stroke(SKColor color, float width) =>
        new() { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width };

    private static void Square(SKCanvas canvas, PointMm center, double size, SKPaint paint) =>
        canvas.DrawRect((float)(center.X - size / 2), (float)(center.Y - size / 2), (float)size, (float)size, paint);
}

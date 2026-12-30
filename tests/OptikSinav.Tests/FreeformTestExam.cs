using OptikSinav.Omr;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>
/// Öğretmenin Word'de hazırlayıp PDF'e çevirdiği bir sınavı taklit eder: 2 sayfa, 6 soru; şıklar alt alta,
/// tek satırda ve iki satırda yazılmış. Aynı çizim hem PDF (metin katmanlı) hem görüntü üretir.
/// </summary>
internal static class FreeformTestExam
{
    public const int PageCount = 2;

    private sealed record Q(int Page, int Number, string Text, string[] Options, string Layout);

    private static readonly Q[] Questions =
    [
        new(1, 1, "Türkiye Cumhuriyeti'nin başkenti neresidir?", ["İstanbul", "Ankara", "İzmir", "Bursa", "Antalya"], "column"),
        new(1, 2, "2 + 3 işleminin sonucu kaçtır?", ["4", "5", "6", "7", "8"], "row"),
        new(1, 3, "Aşağıdakilerden hangisi bir programlama dilidir?", ["HTML", "CSS", "C#", "JSON", "XML"], "column"),
        new(1, 4, "Bir bayt kaç bitten oluşur?", ["2", "4", "8", "16", "32"], "tworows"),
        new(2, 5, "Hangisi bir işletim sistemidir?", ["Excel", "Linux", "Chrome", "Word", "Paint"], "column"),
        new(2, 6, "İkilik sistemde 101 sayısı onluk sistemde kaçtır?", ["3", "4", "5", "6", "7"], "row"),
    ];

    public static byte[] CreatePdf()
    {
        using var stream = new MemoryStream();
        using (var doc = SKDocument.CreatePdf(stream))
        {
            for (var p = 1; p <= PageCount; p++)
            {
                var canvas = doc.BeginPage(595.28f, 841.89f);
                canvas.Scale(72f / 25.4f);
                DrawPage(canvas, p);
                doc.EndPage();
            }
            doc.Close();
        }
        return stream.ToArray();
    }

    /// <summary>Sayfanın sınav içeriği + çerçeve + (isteğe bağlı) öğrenci işaretleri, 150 dpi.</summary>
    public static SKBitmap RenderSheet(int page, SheetQr qr, FrameIdentity? identity, IEnumerable<(OptionBox Box, string Mark)> marks, int dpi = 150)
    {
        var scale = dpi / 25.4f;
        var bitmap = new SKBitmap((int)(210 * scale), (int)(297 * scale));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);
        DrawPage(canvas, page);
        FrameRenderer.Draw(canvas, qr, identity);

        using var pen = new SKPaint { Color = new SKColor(25, 35, 90), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.5f };
        foreach (var (box, mark) in marks.Where(m => m.Box.Page == page))
        {
            var l = box.Label;
            var cx = (float)(l.X + l.Width / 2);
            var cy = (float)(l.Y + l.Height / 2);
            switch (mark)
            {
                case "circle":
                    canvas.DrawCircle(cx, cy, (float)(Math.Max(l.Width, l.Height) / 2 + 1.5), pen);
                    break;
                case "cross":
                    canvas.DrawLine((float)l.X - 0.8f, (float)l.Y - 0.8f, (float)l.Right + 0.8f, (float)l.Bottom + 0.8f, pen);
                    canvas.DrawLine((float)l.X - 0.8f, (float)l.Bottom + 0.8f, (float)l.Right + 0.8f, (float)l.Y - 0.8f, pen);
                    break;
            }
        }
        return bitmap;
    }

    private static void DrawPage(SKCanvas canvas, int page)
    {
        var regular = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
        var bold = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var font = new SKFont(regular, 3.6f);
        using var boldFont = new SKFont(bold, 3.6f);
        using var titleFont = new SKFont(bold, 5f);

        float y = 32;
        if (page == 1)
        {
            canvas.DrawText("BIL101 Programlamaya Giriş — 1. Ara Sınav", 105, 30, SKTextAlign.Center, titleFont, ink);
            canvas.DrawText("Doğru şıkkın harfini yuvarlak içine alınız.", 25, 38, SKTextAlign.Left, font, ink);
            y = 50;
        }

        foreach (var q in Questions.Where(q => q.Page == page))
        {
            canvas.DrawText($"{q.Number}.", 25, y, SKTextAlign.Left, boldFont, ink);
            canvas.DrawText(q.Text, 32, y, SKTextAlign.Left, font, ink);
            y += 8;
            var letters = "ABCDE";
            switch (q.Layout)
            {
                case "column":
                    for (var i = 0; i < q.Options.Length; i++, y += 6.5f)
                        canvas.DrawText($"{letters[i]}) {q.Options[i]}", 32, y, SKTextAlign.Left, font, ink);
                    break;
                case "row":
                    for (var i = 0; i < q.Options.Length; i++)
                        canvas.DrawText($"{letters[i]}) {q.Options[i]}", 32 + i * 30, y, SKTextAlign.Left, font, ink);
                    y += 6.5f;
                    break;
                default: // iki satır
                    for (var i = 0; i < q.Options.Length; i++)
                        canvas.DrawText($"{letters[i]}) {q.Options[i]}", 32 + (i % 3) * 40, y + (i / 3) * 7, SKTextAlign.Left, font, ink);
                    y += 14;
                    break;
            }
            y += 9;
        }
    }
}

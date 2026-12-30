using SkiaSharp;

namespace OptikSinav.Omr;

/// <summary>
/// Form başlığında yazdırılacak bilgiler. ExamId verilirse forma sınavı tanıtan QR kod, BookletCount 1'den büyükse
/// kitapçık türü yuvarlakları basılır.
/// </summary>
public sealed record FormHeader(string? Course = null, string? Exam = null, int? ExamId = null, int BookletCount = 1);

/// <summary>
/// Forma basılacak işaretler (test ve örnek üretimi için). Cevap karakterleri: A-E işaret, '-' boş,
/// '*' iki seçenek birden (A+B), '?' soluk/yarım işaret. Kitapçık türünde de aynı karakterler geçerlidir.
/// </summary>
public sealed record FormFill(string Answers, string? StudentNumber = null, string? Name = null, byte Pencil = 45, char? Booklet = null);

/// <summary>
/// Optik formu çizer: yazdırmak için PDF, test/önizleme için PNG. Ölçüler <see cref="FormLayout"/> ile birebir aynıdır.
/// </summary>
public static class FormRenderer
{
    private const float PointsPerMm = 72f / 25.4f;

    public static byte[] RenderPdf(FormHeader header, int optionCount = 5)
    {
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata
        {
            Title = "Optik Cevap Formu",
            Creator = "Sınav Sonuç ve Analiz Portalı"
        }))
        {
            var canvas = document.BeginPage((float)FormLayout.PageWidth * PointsPerMm, (float)FormLayout.PageHeight * PointsPerMm);
            canvas.Scale(PointsPerMm);
            Draw(canvas, header, optionCount, fill: null);
            document.EndPage();
            document.Close();
        }
        return stream.ToArray();
    }

    public static byte[] RenderPng(FormHeader header, int optionCount = 5, FormFill? fill = null, int dpi = 150)
    {
        using var bitmap = RenderBitmap(header, optionCount, fill, dpi);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static SKBitmap RenderBitmap(FormHeader header, int optionCount = 5, FormFill? fill = null, int dpi = 150)
    {
        var scale = dpi / 25.4f;
        var bitmap = new SKBitmap((int)(FormLayout.PageWidth * scale), (int)(FormLayout.PageHeight * scale));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);
        Draw(canvas, header, optionCount, fill);
        return bitmap;
    }

    /// <summary>Formu milimetre biriminde çizer (çağıran tuval ölçeğini ayarlar).</summary>
    public static void Draw(SKCanvas canvas, FormHeader header, int optionCount, FormFill? fill)
    {
        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Fill };
        using var stroke = new SKPaint { Color = new SKColor(40, 40, 40), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.25f };
        using var gray = new SKPaint { Color = new SKColor(90, 90, 90), IsAntialias = true };
        // Yazı tipleri Skia tarafından önbelleklenir ve paylaşılır; dispose edilmez. Arial yoksa sistem varsayılanı kullanılır.
        var regular = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
        var bold = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold) ?? SKTypeface.Default;

        void Text(string s, double x, double y, float size, SKTextAlign align = SKTextAlign.Left, bool isBold = false, SKPaint? paint = null)
        {
            using var font = new SKFont(isBold ? bold : regular, size);
            canvas.DrawText(s, (float)x, (float)y, align, font, paint ?? black);
        }

        // --- Hizalama ve yön işaretleri
        foreach (var c in FormLayout.MarkerCenters)
        {
            var half = (float)FormLayout.MarkerSize / 2;
            canvas.DrawRect((float)c.X - half, (float)c.Y - half, (float)FormLayout.MarkerSize, (float)FormLayout.MarkerSize, black);
        }
        var o = FormLayout.OrientationMark;
        var oh = (float)FormLayout.OrientationMarkSize / 2;
        canvas.DrawRect((float)o.X - oh, (float)o.Y - oh, (float)FormLayout.OrientationMarkSize, (float)FormLayout.OrientationMarkSize, black);

        // --- Başlık
        Text("OPTİK CEVAP FORMU", 105, 17.5, 5.2f, SKTextAlign.Center, isBold: true);
        var subtitle = string.Join("  ·  ", new[] { header.Course, header.Exam }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (subtitle.Length > 0)
        {
            // Üniversite ve bölümle birlikte ad uzayabilir: önce yazı küçülür, yine sığmazsa sonu kısaltılır.
            const float maxWidth = 160, smallest = 2.2f;
            using var measure = new SKFont(regular, 3f);
            var size = Math.Clamp(3f * maxWidth / Math.Max(1, measure.MeasureText(subtitle)), smallest, 3f);
            measure.Size = size;
            while (subtitle.Length > 10 && measure.MeasureText(subtitle) > maxWidth) subtitle = subtitle[..^2].TrimEnd() + "…";
            Text(subtitle, 105, 24, size, SKTextAlign.Center, paint: gray);
        }

        // --- Ad soyad
        Text("AD SOYAD (büyük harflerle okunaklı yazınız)", FormLayout.NameBox.X, FormLayout.NameBox.Y - 1.3, 2.5f, isBold: true);
        var nb = FormLayout.NameBox;
        using (var boxStroke = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.35f })
            canvas.DrawRoundRect((float)nb.X, (float)nb.Y, (float)nb.Width, (float)nb.Height, 1.2f, 1.2f, boxStroke);

        // --- Öğrenci numarası
        Text("ÖĞRENCİ NUMARASI", FormLayout.NumberWriteBox.X, FormLayout.NumberWriteBox.Y - 1.3, 2.5f, isBold: true);
        for (var col = 0; col < FormLayout.NumberColumns; col++)
        {
            var x = FormLayout.NumberColumnX0 + col * FormLayout.NumberColumnPitch;
            canvas.DrawRect((float)(x - 3), (float)FormLayout.NumberWriteBox.Y, 6, (float)FormLayout.NumberWriteBox.Height, stroke);
            for (var d = 0; d < 10; d++)
            {
                var p = FormLayout.NumberBubble(col, d);
                canvas.DrawCircle((float)p.X, (float)p.Y, (float)FormLayout.NumberBubbleRadius, stroke);
            }
        }
        for (var d = 0; d < 10; d++)
            Text(d.ToString(), FormLayout.NumberColumnX0 - 5.6, FormLayout.NumberBubble(0, d).Y + 0.9, 2.4f, SKTextAlign.Center, paint: gray);

        // --- Kurallar
        double ix = 100, iy = 56;
        Text("DOLDURMA KURALLARI", ix, iy, 2.8f, isBold: true);
        string[] rules =
        [
            "• Kurşun kalem (2B) veya koyu renkli kalem kullanın.",
            "• Yuvarlağı taşırmadan tamamen doldurun.",
            "• Her soru için yalnızca BİR seçenek işaretleyin.",
            "• Değiştirmek istediğiniz işareti iyice silin.",
            "• Öğrenci numaranızı yazıp altındaki yuvarlakları doldurun.",
            "• Kâğıdı katlamayın; köşelerdeki siyah kareleri kapatmayın."
        ];
        for (var i = 0; i < rules.Length; i++) Text(rules[i], ix, iy + 5.5 + i * 4.6, 2.5f);
        var ey = iy + 5.5 + rules.Length * 4.6 + 3;
        Text("Doğru:", ix, ey + 0.9, 2.5f, isBold: true);
        canvas.DrawCircle((float)(ix + 13), (float)ey, 2.1f, black);
        Text("Yanlış:", ix + 22, ey + 0.9, 2.5f, isBold: true);
        for (var i = 0; i < 3; i++) canvas.DrawCircle((float)(ix + 36 + i * 6.5), (float)ey, 2.1f, stroke);
        using (var pen = new SKPaint { Color = SKColors.Black, StrokeWidth = 0.5f, IsAntialias = true, Style = SKPaintStyle.Stroke })
        {
            canvas.DrawLine((float)(ix + 34.5), (float)ey, (float)(ix + 35.8), (float)(ey + 1.3), pen);
            canvas.DrawLine((float)(ix + 35.8), (float)(ey + 1.3), (float)(ix + 37.8), (float)(ey - 1.5), pen);
            canvas.DrawLine((float)(ix + 40.8), (float)(ey - 1.4), (float)(ix + 43.8), (float)(ey + 1.4), pen);
            canvas.DrawLine((float)(ix + 40.8), (float)(ey + 1.4), (float)(ix + 43.8), (float)(ey - 1.4), pen);
            canvas.DrawCircle((float)(ix + 49), (float)ey, 0.9f, black);
        }

        // --- Kitapçık türü
        if (header.BookletCount > 1)
        {
            var bb = FormLayout.BookletBox;
            using (var boxStroke = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.35f })
                canvas.DrawRoundRect((float)bb.X, (float)bb.Y, (float)bb.Width, (float)bb.Height, 1.2f, 1.2f, boxStroke);
            Text("KİTAPÇIK TÜRÜ (işaretleyiniz)", bb.X + bb.Width / 2, bb.Y + 3.6, 2.4f, SKTextAlign.Center, isBold: true);
            for (var i = 0; i < Math.Min(header.BookletCount, FormLayout.MaxBooklets); i++)
            {
                var p = FormLayout.BookletBubble(i);
                Text(((char)('A' + i)).ToString(), p.X, p.Y - 3.4, 2.6f, SKTextAlign.Center, isBold: true);
                canvas.DrawCircle((float)p.X, (float)p.Y, (float)FormLayout.BookletBubbleRadius, stroke);
            }
        }

        // --- Cevaplar
        Text("CEVAPLAR", FormLayout.AnswerBlockX0, FormLayout.AnswerRowY0 - 9, 2.8f, isBold: true);
        var blocks = FormLayout.MaxQuestions / FormLayout.RowsPerBlock;
        for (var b = 0; b < blocks; b++)
        {
            for (var opt = 0; opt < optionCount; opt++)
            {
                var p = FormLayout.AnswerBubble(b * FormLayout.RowsPerBlock, opt);
                Text(((char)('A' + opt)).ToString(), p.X, FormLayout.AnswerRowY0 - 4.2, 2.6f, SKTextAlign.Center, isBold: true);
            }
        }
        for (var q = 0; q < FormLayout.MaxQuestions; q++)
        {
            var first = FormLayout.AnswerBubble(q, 0);
            Text((q + 1).ToString(), FormLayout.AnswerLabelX(q) + 6.2, first.Y + 0.95, 2.6f, SKTextAlign.Right, isBold: true);
            for (var opt = 0; opt < optionCount; opt++)
            {
                var p = FormLayout.AnswerBubble(q, opt);
                canvas.DrawCircle((float)p.X, (float)p.Y, (float)FormLayout.AnswerBubbleRadius, stroke);
            }
        }

        Text("Sınav Sonuç ve Analiz Portalı · Optik Form v1", 105, 285, 2.2f, SKTextAlign.Center, paint: gray);

        // Sınava özel form: QR kod sınavı tanıtır; başka sınavın formu okutulursa uyarı verilir.
        if (header.ExamId is { } examId)
        {
            FrameRenderer.DrawQr(canvas, FormLayout.QrRect, new SheetQr(SheetQr.OpticalForm, examId).Encode());
            Text($"Sınav #{examId}", FormLayout.QrRect.X - 2, FormLayout.QrRect.Y + FormLayout.QrRect.Height / 2 + 1, 2.4f, SKTextAlign.Right, paint: gray);
        }

        if (fill is not null) DrawFill(canvas, fill, regular);
    }

    private static void DrawFill(SKCanvas canvas, FormFill fill, SKTypeface typeface)
    {
        using var pencil = new SKPaint { Color = new SKColor(fill.Pencil, fill.Pencil, fill.Pencil), IsAntialias = true };

        void Mark(PointMm p, double radius, double scale = 0.92) =>
            canvas.DrawCircle((float)p.X, (float)p.Y, (float)(radius * scale), pencil);

        for (var q = 0; q < Math.Min(fill.Answers.Length, FormLayout.MaxQuestions); q++)
        {
            var c = char.ToUpperInvariant(fill.Answers[q]);
            if (c is >= 'A' and <= 'E') Mark(FormLayout.AnswerBubble(q, c - 'A'), FormLayout.AnswerBubbleRadius);
            else if (c == '*') { Mark(FormLayout.AnswerBubble(q, 0), FormLayout.AnswerBubbleRadius); Mark(FormLayout.AnswerBubble(q, 1), FormLayout.AnswerBubbleRadius); }
            else if (c == '?') Mark(FormLayout.AnswerBubble(q, 2), FormLayout.AnswerBubbleRadius, 0.35);
        }

        switch (fill.Booklet)
        {
            case >= 'A' and <= 'D': Mark(FormLayout.BookletBubble(fill.Booklet.Value - 'A'), FormLayout.BookletBubbleRadius); break;
            case '*': Mark(FormLayout.BookletBubble(0), FormLayout.BookletBubbleRadius); Mark(FormLayout.BookletBubble(1), FormLayout.BookletBubbleRadius); break;
            case '?': Mark(FormLayout.BookletBubble(1), FormLayout.BookletBubbleRadius, 0.35); break;
        }

        if (fill.StudentNumber is not null)
        {
            using var font = new SKFont(typeface, 5f);
            for (var col = 0; col < Math.Min(fill.StudentNumber.Length, FormLayout.NumberColumns); col++)
            {
                var ch = fill.StudentNumber[col];
                var x = FormLayout.NumberColumnX0 + col * FormLayout.NumberColumnPitch;
                canvas.DrawText(ch.ToString(), (float)x, (float)(FormLayout.NumberWriteBox.Bottom - 1.4), SKTextAlign.Center, font, pencil);
                if (char.IsDigit(ch)) Mark(FormLayout.NumberBubble(col, ch - '0'), FormLayout.NumberBubbleRadius);
            }
        }

        if (fill.Name is not null)
        {
            using var font = new SKFont(typeface, 7f);
            canvas.DrawText(fill.Name, (float)(FormLayout.NameBox.X + 4), (float)(FormLayout.NameBox.Bottom - 4), SKTextAlign.Left, font, pencil);
        }
    }
}

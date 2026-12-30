using SkiaSharp;

namespace OptikSinav.Omr;

/// <summary>Serbest kâğıt çerçevesinin kimlik satırı içeriği.</summary>
public sealed record FrameIdentity(string? StudentNumber = null, string? StudentName = null);

/// <summary>
/// Serbest sınav kâğıdı çerçevesini (köşe işaretleri, yön işareti, QR, kimlik satırı) SkiaSharp tuvaline çizer.
/// Sunucu PDF'e basarken aynı ölçüleri PDFsharp ile kullanır; burada üretilen görüntüler kimlik satırı ve
/// örnek/test kâğıtları içindir.
/// </summary>
public static class FrameRenderer
{
    /// <summary>Çerçeveyi mm biriminde çizer (çağıran tuval ölçeğini ayarlar).</summary>
    public static void Draw(SKCanvas canvas, SheetQr qr, FrameIdentity? identity)
    {
        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false };

        foreach (var c in FreeformLayout.MarkerCenters)
            Square(canvas, c, FreeformLayout.MarkerSize, black);
        Square(canvas, FreeformLayout.OrientationMark, FreeformLayout.OrientationMarkSize, black);

        DrawQr(canvas, FreeformLayout.QrRect, qr.Encode());
        DrawIdentityStrip(canvas, qr, identity);
    }

    /// <summary>Üst kenar boşluğundaki kimlik satırı (mm biriminde, IdentityStrip içinde).</summary>
    public static void DrawIdentityStrip(SKCanvas canvas, SheetQr qr, FrameIdentity? identity)
    {
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var gray = new SKPaint { Color = new SKColor(90, 90, 90), IsAntialias = true };
        using var line = new SKPaint { Color = new SKColor(60, 60, 60), StrokeWidth = 0.25f, IsAntialias = true, Style = SKPaintStyle.Stroke };
        var regular = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
        var bold = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var labelFont = new SKFont(bold, 3.2f);
        using var smallFont = new SKFont(regular, 2.4f);

        var strip = FreeformLayout.IdentityStrip;
        var baseline = (float)(strip.Y + 8.2); // el yazısı satırı: alt çizgi yazı alanlarının içinde kalır

        if (identity?.StudentName is not null || identity?.StudentNumber is not null)
        {
            // Öğrenci listesiyle basılmış kâğıt: kimlik QR'dan gelir, satır yalnızca öğrencinin kendi kâğıdını tanıması içindir.
            using var nameFont = new SKFont(bold, 3.6f);
            canvas.DrawText($"{identity.StudentNumber}  {identity.StudentName}".Trim(), (float)strip.X, baseline, SKTextAlign.Left, nameFont, ink);
        }
        else if (qr.Page == 1)
        {
            canvas.DrawText("Ad Soyad:", (float)strip.X, baseline, SKTextAlign.Left, labelFont, ink);
            var n = FreeformLayout.NameWriteArea;
            canvas.DrawLine((float)n.X, baseline + 1.2f, (float)n.Right, baseline + 1.2f, line);
            canvas.DrawText("No:", (float)(FreeformLayout.NumberWriteArea.X - 7.5), baseline, SKTextAlign.Left, labelFont, ink);
            var no = FreeformLayout.NumberWriteArea;
            canvas.DrawLine((float)no.X, baseline + 1.2f, (float)no.Right, baseline + 1.2f, line);
        }

        canvas.DrawText($"Kopya {qr.CopyNo} · Sayfa {qr.Page}/{qr.PageCount}", (float)strip.Right, (float)FreeformLayout.CaptionBaselineY, SKTextAlign.Right, smallFont, gray);
    }

    /// <summary>Kimlik satırını PDF'e gömülecek PNG olarak üretir (12 px/mm).</summary>
    public static byte[] RenderIdentityStripPng(SheetQr qr, FrameIdentity? identity, int pxPerMm = 12)
    {
        var strip = FreeformLayout.IdentityStrip;
        using var bitmap = new SKBitmap((int)(strip.Width * pxPerMm), (int)(strip.Height * pxPerMm));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(pxPerMm);
            canvas.Translate((float)-strip.X, (float)-strip.Y);
            DrawIdentityStrip(canvas, qr, identity);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>QR kodu verilen kareye modül modül çizer (vektörel; PDF'te de aynı yöntem kullanılır).</summary>
    public static void DrawQr(SKCanvas canvas, RectMm rect, string text)
    {
        var modules = QrCodes.Encode(text);
        var n = modules.GetLength(0);
        var size = (float)(Math.Min(rect.Width, rect.Height) / n);
        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
                if (modules[x, y])
                    canvas.DrawRect((float)rect.X + x * size, (float)rect.Y + y * size, size + 0.01f, size + 0.01f, black);
    }

    private static void Square(SKCanvas canvas, PointMm center, double size, SKPaint paint)
    {
        var half = (float)size / 2;
        canvas.DrawRect((float)center.X - half, (float)center.Y - half, (float)size, (float)size, paint);
    }
}

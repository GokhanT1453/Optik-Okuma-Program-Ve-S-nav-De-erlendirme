using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>
/// Bir sayfa görüntüsünü telefonla çekilmiş fotoğrafa dönüştürür: masa zemini, eğiklik, perspektif, gölge,
/// döndürme ve JPEG sıkıştırma.
/// </summary>
internal static class PhotoSim
{
    public static byte[] Photograph(SKBitmap page, float rotateDegrees = 0, float perspective = 0, bool shadow = false,
        int quarterTurns = 0, int quality = 85, float scale = 1.15f)
    {
        using var pageImage = SKImage.FromBitmap(page);

        const int w = 1700, h = 2250;
        using var photo = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(photo))
        {
            canvas.Clear(new SKColor(126, 112, 98)); // ahşap masa

            var m = SKMatrix.CreateTranslation(-page.Width / 2f, -page.Height / 2f);
            m = m.PostConcat(SKMatrix.CreateRotationDegrees(rotateDegrees));
            m = m.PostConcat(SKMatrix.CreateScale(scale * 1240f / page.Width, scale * 1240f / page.Width));
            var persp = SKMatrix.Identity;
            persp.Persp1 = perspective; // üstü uzak, altı yakın (eğik çekim)
            m = m.PostConcat(persp);
            m = m.PostConcat(SKMatrix.CreateTranslation(w / 2f, h / 2f));

            canvas.SetMatrix(m);
            canvas.DrawImage(pageImage, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
            canvas.ResetMatrix();

            if (shadow)
            {
                using var paint = new SKPaint
                {
                    Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h),
                        [new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 110)], SKShaderTileMode.Clamp)
                };
                canvas.DrawRect(0, 0, w, h, paint);
            }
        }

        var final = photo;
        for (var i = 0; i < quarterTurns; i++)
        {
            var rotated = new SKBitmap(final.Height, final.Width);
            using (var c = new SKCanvas(rotated))
            {
                c.Translate(rotated.Width, 0);
                c.RotateDegrees(90);
                c.DrawBitmap(final, 0, 0);
            }
            if (final != photo) final.Dispose();
            final = rotated;
        }

        using var image = SKImage.FromBitmap(final);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        if (final != photo) final.Dispose();
        return data.ToArray();
    }
}

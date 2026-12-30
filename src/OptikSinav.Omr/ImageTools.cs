using SkiaSharp;

namespace OptikSinav.Omr;

/// <summary>Ekrandaki kamera görüntüsünün bir bölümü; değerler görüntünün genişliğine / yüksekliğine oranıdır.</summary>
public readonly record struct ViewArea(double X, double Y, double Width, double Height);

public static class ImageTools
{
    /// <summary>
    /// Telefonun kamerasıyla çekilen fotoğraftan ekranda çerçevelenen bölümü alır, dik duruma getirir ve küçültür.
    /// </summary>
    /// <param name="viewRatio">Ekrandaki kamera görüntüsünün en / boy oranı. Fotoğraf farklı orandaysa ortası gösterilmiştir.</param>
    /// <param name="area">Çerçevenin (ve çevresindeki payın) ekrandaki görüntüye göre yeri.</param>
    /// <param name="paperTopAtRight">Yatay form dik ekrana yan sığdırıldı: kâğıdın üstü ekranın sağında, sonuç sola çevrilir.</param>
    public static byte[] CropToFrame(byte[] data, double viewRatio, ViewArea area, bool paperTopAtRight = false, int maxSide = 2400, int quality = 88)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data)) ?? throw new OmrException("Fotoğraf okunamadı.");
        using var raw = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(raw.Info, raw.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new OmrException("Fotoğraf çözülemedi.");

        // Telefonlar pikselleri çoğu zaman yan kaydeder, doğru yönü dosyadaki bilgiye (EXIF) yazar.
        var origin = codec.EncodedOrigin;
        var swapped = origin >= SKEncodedOrigin.LeftTop;
        float w = swapped ? raw.Height : raw.Width, h = swapped ? raw.Width : raw.Height;

        // Ekranda görünen bölüm, sonra onun içindeki çerçeve
        var (shownW, shownH) = w / h > viewRatio ? ((float)(h * viewRatio), h) : (w, (float)(w / viewRatio));
        float left = Math.Max(0, (w - shownW) / 2 + (float)area.X * shownW), top = Math.Max(0, (h - shownH) / 2 + (float)area.Y * shownH);
        float right = Math.Min(w, (w - shownW) / 2 + (float)(area.X + area.Width) * shownW), bottom = Math.Min(h, (h - shownH) / 2 + (float)(area.Y + area.Height) * shownH);
        float cropW = Math.Max(1, right - left), cropH = Math.Max(1, bottom - top);

        var scale = Math.Min(1f, maxSide / Math.Max(cropW, cropH));
        var (outW, outH) = paperTopAtRight ? (cropH, cropW) : (cropW, cropH);
        using var result = new SKBitmap(new SKImageInfo(Math.Max(1, (int)(outW * scale)), Math.Max(1, (int)(outH * scale)), SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(result))
        using (var image = SKImage.FromBitmap(raw))
        {
            canvas.Scale(scale);
            if (paperTopAtRight) { canvas.Translate(0, cropW); canvas.RotateDegrees(-90); }
            canvas.Translate(-left, -top);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: canvas.Translate(w, 0); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.BottomRight: canvas.Translate(w, h); canvas.RotateDegrees(180); break;
                case SKEncodedOrigin.BottomLeft: canvas.Translate(0, h); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.RightTop: canvas.Translate(w, 0); canvas.RotateDegrees(90); break;
                case SKEncodedOrigin.RightBottom: canvas.Translate(w, h); canvas.RotateDegrees(-90); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.LeftBottom: canvas.Translate(0, h); canvas.RotateDegrees(-90); break;
            }
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var final = SKImage.FromBitmap(result);
        using var encoded = final.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }

    /// <summary>Görüntüyü saat yönünde çeyrek turlar kadar döndürür (JPEG).</summary>
    public static byte[] Rotate(byte[] data, int quarterTurns, int quality = 90)
    {
        using var source = SKBitmap.Decode(data) ?? throw new OmrException("Görüntü çözülemedi.");
        var turns = ((quarterTurns % 4) + 4) % 4;
        var (w, h) = turns % 2 == 0 ? (source.Width, source.Height) : (source.Height, source.Width);
        using var target = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(target))
        {
            if (turns == 1) canvas.Translate(w, 0);
            else if (turns == 2) canvas.Translate(w, h);
            else if (turns == 3) canvas.Translate(0, h);
            canvas.RotateDegrees(90 * turns);
            canvas.DrawBitmap(source, 0, 0);
        }
        using var image = SKImage.FromBitmap(target);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }

    /// <summary>
    /// Taranmış sayfa boş mu (arkalı önlü taramada boş arka yüz)? Kenarlardaki tarayıcı gölgesi sayılmaz. Fotoğraftaki masa
    /// veya renkli baskı da "dolu" sayılır; kuşkuda kalınca sayfa boş kabul edilmez.
    /// </summary>
    public static bool IsBlankPage(byte[] data)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data))
            ?? throw new OmrException("Dosya bir görüntü değil. JPEG veya PNG kullanın.");
        var dims = codec.GetScaledDimensions(Math.Min(1f, 1000f / Math.Max(codec.Info.Width, codec.Info.Height)));
        using var bitmap = new SKBitmap(new SKImageInfo(dims.Width, dims.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new OmrException("Görüntü çözülemedi.");

        int left = bitmap.Width / 20, top = bitmap.Height / 20, marked = 0, all = 0;
        var pixels = bitmap.GetPixelSpan();
        for (var y = top; y < bitmap.Height - top; y++)
            for (var x = left; x < bitmap.Width - left; x++, all++)
            {
                var i = y * bitmap.RowBytes + x * 4;
                if (Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) < 170) marked++;
            }
        return marked < all * 0.001;
    }

    /// <summary>
    /// Görüntüyü küçültüp JPEG olarak yeniden kodlar. Telefonda yükleme boyutunu (12 MP ≈ 4 MB → ~400 KB) düşürür;
    /// sunucuda EXIF meta verisini (konum, cihaz) siler. Görüntü olmayan dosyada <see cref="OmrException"/> fırlatır.
    /// </summary>
    public static byte[] ToJpeg(byte[] data, int maxSide = 2400, int quality = 85)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data))
            ?? throw new OmrException("Dosya bir görüntü değil. JPEG veya PNG kullanın.");

        var info = codec.Info;
        var scale = Math.Min(1f, maxSide / (float)Math.Max(info.Width, info.Height));
        var dims = codec.GetScaledDimensions(scale);

        var bitmap = new SKBitmap(new SKImageInfo(dims.Width, dims.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var result = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            throw new OmrException("Görüntü çözülemedi.");
        }

        // JPEG çözücü yalnızca 1/2, 1/4, 1/8 ölçekleyebilir; hedefin hâlâ üstündeyse tam boyuta getir.
        if (Math.Max(bitmap.Width, bitmap.Height) > maxSide)
        {
            var s = maxSide / (float)Math.Max(bitmap.Width, bitmap.Height);
            var resized = bitmap.Resize(
                new SKImageInfo(Math.Max(1, (int)(bitmap.Width * s)), Math.Max(1, (int)(bitmap.Height * s)), SKColorType.Rgba8888, SKAlphaType.Premul),
                new SKSamplingOptions(SKFilterMode.Linear));
            bitmap.Dispose();
            bitmap = resized;
        }

        using var _ = bitmap;
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }
}

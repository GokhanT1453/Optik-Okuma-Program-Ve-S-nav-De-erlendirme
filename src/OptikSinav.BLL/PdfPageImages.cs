using OptikSinav.Omr;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Exceptions;

namespace OptikSinav.BLL;

/// <summary>Tarayıcının ürettiği PDF'in bir sayfasındaki kâğıt görüntüsü; çıkarılamadıysa nedeni.</summary>
public sealed record PdfPageImage(int Page, byte[]? Image, string? Error);

/// <summary>
/// Taranmış PDF'ten sayfa görüntülerini çıkarır. Sayfa yeniden çizilmez: tarayıcının sayfaya koyduğu resim olduğu gibi alınır,
/// böylece çözünürlük kaybolmaz.
/// </summary>
public static class PdfPageImages
{
    public const int MaxPages = 400;

    /// <exception cref="OmrException">PDF açılamadığında veya çok uzun olduğunda.</exception>
    public static IEnumerable<PdfPageImage> Read(Stream pdf)
    {
        using var document = Open(pdf);
        if (document.NumberOfPages > MaxPages)
            throw new OmrException($"PDF {document.NumberOfPages} sayfa; bir dosyada en fazla {MaxPages} sayfa olabilir. Dosyayı bölüp yükleyin.");

        for (var number = 1; number <= document.NumberOfPages; number++)
        {
            byte[]? image = null;
            string? error = null;
            try
            {
                image = Extract(document.GetPage(number), out error);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) // bozuk bir sayfa diğerlerini durdurmaz
            {
                error = "Sayfa çözülemedi.";
            }
            yield return new PdfPageImage(number, image, error);
        }
    }

    private static PdfDocument Open(Stream pdf)
    {
        try
        {
            return PdfDocument.Open(pdf);
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new OmrException("PDF şifreli. Şifresiz kaydedip yeniden yükleyin.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new OmrException("PDF açılamadı; dosya bozuk olabilir.");
        }
    }

    private static byte[]? Extract(Page page, out string? error)
    {
        error = null;
        double pageArea = page.Width * page.Height;
        // Küçük resimler (logo, tarayıcı damgası) atlanır.
        var images = page.GetImages().Where(i => !i.IsImageMask && Area(i) >= pageArea * 0.01).OrderByDescending(Area).ToList();
        if (images.Count == 0)
        {
            error = "Bu sayfada taranmış görüntü yok.";
            return null;
        }

        const string undecodable = "Sayfadaki görüntünün biçimi desteklenmiyor. Tarayıcıda \"JPEG\" veya \"renkli\" seçeneğini kullanın ya da sayfaları resim olarak kaydedin.";
        // Çoğu tarayıcı sayfayı tek resim olarak koyar.
        foreach (var whole in images.Where(i => Area(i) >= pageArea * 0.6).OrderByDescending(i => (long)i.WidthInSamples * i.HeightInSamples))
            if (Decode(whole) is { } data) return data;
        if (images.Any(i => Area(i) >= pageArea * 0.6))
        {
            error = undecodable;
            return null;
        }

        // Bazıları şeritlere böler: şeritler sayfadaki yerlerine dizilir.
        var decoded = images.Select(i => (Image: i, Data: Decode(i))).ToList();
        if (page.Rotation.Value % 360 != 0 || decoded.Any(d => d.Data is null))
        {
            error = undecodable;
            return null;
        }
        var scale = decoded.Max(d => d.Image.WidthInSamples / d.Image.BoundingBox.Width);
        scale = Math.Min(scale, 3500 / Math.Max(page.Width, page.Height));
        using var bitmap = new SKBitmap(new SKImageInfo((int)(page.Width * scale), (int)(page.Height * scale), SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            foreach (var (image, data) in decoded)
            {
                using var strip = SKImage.FromEncodedData(data);
                var b = image.BoundingBox;
                var target = new SKRect((float)(b.Left * scale), (float)((page.Height - b.Top) * scale), (float)(b.Right * scale), (float)((page.Height - b.Bottom) * scale));
                canvas.DrawImage(strip, target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }
        }
        using var result = SKImage.FromBitmap(bitmap);
        using var encoded = result.Encode(SKEncodedImageFormat.Jpeg, 90);
        return encoded.ToArray();
    }

    private static double Area(IPdfImage image) => Math.Abs(image.BoundingBox.Width * image.BoundingBox.Height);

    private static byte[]? Decode(IPdfImage image)
    {
        var raw = image.RawMemory.Span;
        if (raw.Length > 3 && raw[0] == 0xFF && raw[1] == 0xD8) return raw.ToArray(); // JPEG: olduğu gibi
        return image.TryGetPng(out var png) ? png : null;
    }
}
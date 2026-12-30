using System.Text.RegularExpressions;
using OptikSinav.Omr;
using OptikSinav.BLL.Freeform;
using SkiaSharp;

namespace OptikSinav.BLL.WordPapers;

/// <param name="Width">Resmin piksel boyutu.</param>
public sealed record StoredPicture(string File, int Width, int Height);

/// <summary>
/// Yapıştırılan resimlerin dosyaları (App_Data/templates/{sınavId}/word). Yüklenen dosya olduğu gibi saklanmaz: çözülür,
/// küçültülür, beyaz zemine yeniden çizilir. Dosya değişmez; adı tahmin edilemez.
/// </summary>
public partial class WordPaperStore(QuestionPaperStore papers)
{
    private const int MaxSide = 1800, MaxFiles = 300;

    [GeneratedRegex(@"^[0-9a-f]{32}\.(png|jpg)$", RegexOptions.CultureInvariant)]
    private static partial Regex FileName();

    private string Dir(int examId) => Path.Combine(papers.Dir(examId), "word");

    /// <summary>Resmin yolu; ad geçersizse veya dosya yoksa null.</summary>
    public string? Find(int examId, string? file) =>
        file is not null && FileName().IsMatch(file) && Path.Combine(Dir(examId), file) is var path && File.Exists(path) ? path : null;

    public byte[]? Load(int examId, string file) => Find(examId, file) is { } path ? File.ReadAllBytes(path) : null;

    /// <exception cref="OmrException">Dosya görüntü değilse veya sınavda çok resim varsa.</exception>
    public async Task<StoredPicture> SaveAsync(int examId, byte[] data)
    {
        if (Directory.Exists(Dir(examId)) && Directory.EnumerateFiles(Dir(examId)).Count() >= MaxFiles)
            throw new OmrException($"Bir sınav kâğıdına en çok {MaxFiles} resim eklenebilir.");
        var (bytes, extension, width, height) = Encode(data);
        var file = $"{Guid.NewGuid():N}.{extension}";
        Directory.CreateDirectory(Dir(examId));
        await File.WriteAllBytesAsync(Path.Combine(Dir(examId), file), bytes);
        return new StoredPicture(file, width, height);
    }

    /// <summary>Kâğıtta kullanılmayan resimleri siler (kâğıt kesinleşince).</summary>
    public void DeleteUnused(int examId, IReadOnlySet<string> used)
    {
        if (!Directory.Exists(Dir(examId))) return;
        foreach (var path in Directory.EnumerateFiles(Dir(examId)).Where(p => !used.Contains(Path.GetFileName(p)))) File.Delete(path);
    }

    private static (byte[] Bytes, string Extension, int Width, int Height) Encode(byte[] data)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data));
        if (codec is null || codec.Info.Width is < 1 or > 12_000 || codec.Info.Height is < 1 or > 12_000)
            throw new OmrException("Resim okunamadı. Resmi ekran alıntısı olarak yapıştırmayı deneyin.");
        using var source = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(source.Info, source.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new OmrException("Resim çözülemedi. Resmi ekran alıntısı olarak yapıştırmayı deneyin.");

        var scale = Math.Min(1f, MaxSide / (float)Math.Max(source.Width, source.Height));
        int width = Math.Max(1, (int)Math.Round(source.Width * scale)), height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(target))
        using (var image = SKImage.FromBitmap(source))
        {
            canvas.Clear(SKColors.White); // saydam zemin kâğıtta beyazdır
            canvas.DrawImage(image, SKRect.Create(width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var final = SKImage.FromBitmap(target);
        using var png = final.Encode(SKEncodedImageFormat.Png, 100);
        if (png.Size <= 1_500_000) return (png.ToArray(), "png", width, height);
        using var jpeg = final.Encode(SKEncodedImageFormat.Jpeg, 90); // fotoğraf PNG olarak çok yer kaplar
        return (jpeg.ToArray(), "jpg", width, height);
    }
}

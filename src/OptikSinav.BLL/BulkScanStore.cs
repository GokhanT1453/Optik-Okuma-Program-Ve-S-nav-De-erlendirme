using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using OptikSinav.Omr;

namespace OptikSinav.BLL;

/// <summary>Toplu okutmada yüklenen bir sayfa. Token boşsa sayfa okunmayacaktır; nedeni Error'da (boş sayfada Blank).</summary>
public sealed record BulkPage(string? Token, string Name, string? Error = null, bool Blank = false);

/// <summary>
/// Toplu okutmada yüklenmiş ama henüz okunmamış sayfaların geçici klasörü ({veri}/bulk/{sınavId}). Okunan sayfa hemen silinir;
/// yarım kalanlar bir gün sonra temizlenir.
/// </summary>
public class BulkScanStore(ScanImageStore scans, ILogger<BulkScanStore> logger)
{
    public const long MaxPdfBytes = 100 * 1024 * 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    private string Root => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(scans.Root).TrimEnd(Path.DirectorySeparatorChar))!, "bulk");
    private string PathOf(int examId, string token) => Path.Combine(Root, examId.ToString(), token + ".img");

    /// <summary>Bir görüntüyü veya PDF'in bütün sayfalarını sıraya koyar. PDF uzantısından değil içeriğinden tanınır.</summary>
    /// <exception cref="OmrException">Dosya görüntü veya PDF değilse, çok büyükse.</exception>
    public async Task<IReadOnlyList<BulkPage>> AddAsync(int examId, UploadedFile file)
    {
        if (file.Length == 0) throw new OmrException("Boş dosya yüklendi.");
        var name = Path.GetFileName(file.Name);

        await using var stream = file.Open();
        var head = new byte[5];
        var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        if (read < 5 || !head.AsSpan().StartsWith("%PDF"u8))
            return [await AddImageAsync(examId, await ScanImageStore.ReadUploadAsync(file), name)];

        if (file.Length > MaxPdfBytes) throw new OmrException($"PDF en fazla {MaxPdfBytes / 1024 / 1024} MB olabilir. Dosyayı bölüp yükleyin.");
        var pages = new List<BulkPage>();
        foreach (var page in PdfPageImages.Read(stream))
        {
            var pageName = $"{name}, {page.Page}. sayfa";
            pages.Add(page.Image is null ? new BulkPage(null, pageName, page.Error) : await AddImageAsync(examId, page.Image, pageName));
        }
        return pages;
    }

    private async Task<BulkPage> AddImageAsync(int examId, byte[] image, string name)
    {
        try
        {
            // Arkalı önlü taramada kâğıtların boş arka yüzleri okunamayan kâğıt gibi görünmesin.
            if (ImageTools.IsBlankPage(image)) return new BulkPage(null, name, "Boş sayfa; atlandı.", Blank: true);
        }
        catch (OmrException ex)
        {
            return new BulkPage(null, name, ex.Message);
        }
        var token = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(examId, token))!);
        await File.WriteAllBytesAsync(PathOf(examId, token), image);
        return new BulkPage(token, name);
    }

    /// <summary>Sayfaların içeriği; biri bile yoksa null.</summary>
    public async Task<IReadOnlyList<byte[]>?> LoadAsync(int examId, IReadOnlyList<string> tokens)
    {
        var result = new List<byte[]>();
        foreach (var token in tokens)
        {
            if (Find(examId, token) is not { } path) return null;
            result.Add(await File.ReadAllBytesAsync(path));
        }
        return result.Count == 0 ? null : result;
    }

    public string? Find(int examId, string? token) =>
        ScanImageStore.IsValidId(token) && File.Exists(PathOf(examId, token!)) ? PathOf(examId, token!) : null;

    public void Delete(int examId, IEnumerable<string> tokens)
    {
        foreach (var token in tokens)
            if (Find(examId, token) is { } path) TryDelete(path);
    }

    /// <summary>Yarım bırakılmış yüklemeleri siler.</summary>
    public void DeleteExpired()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var path in Directory.EnumerateFiles(Root, "*.img", SearchOption.AllDirectories))
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > Lifetime) TryDelete(path);
    }

    /// <summary>Aynı dosyanın ikinci kez okutulduğunu anlamak için içerik özeti (sayfaların seçilme sırası önemsizdir).</summary>
    public static string Hash(IReadOnlyList<byte[]> pages) => pages.Count == 1
        ? Convert.ToHexStringLower(SHA256.HashData(pages[0]))
        : Convert.ToHexStringLower(SHA256.HashData([.. pages.Select(SHA256.HashData).OrderBy(Convert.ToHexString, StringComparer.Ordinal).SelectMany(h => h)]));

    private void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Geçici sayfa silinemedi; sonraki temizlikte yeniden denenecek");
        }
    }
}
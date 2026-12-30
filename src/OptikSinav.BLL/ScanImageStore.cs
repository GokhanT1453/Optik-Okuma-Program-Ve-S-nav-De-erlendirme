using Microsoft.Extensions.Logging;
using OptikSinav.Omr;

namespace OptikSinav.BLL;

public enum ScanImageKind { Full, Name, Number }

public sealed record StoredScan(string ImageId, string RelativePath, OmrReadResult? Omr, string? OmrError);

/// <summary>
/// Okutulan kâğıt görüntülerini saklar (App_Data/scans/{sınavId}/…). Klasör wwwroot dışında olduğundan
/// görüntüler yalnızca yetki kontrolü yapan aksiyon üzerinden açılabilir.
///
/// Güvenlik / KVKK:
///  • Yüklenen dosyanın uzantısına güvenilmez; görüntü olarak çözülemeyen dosya reddedilir.
///  • Görüntü yeniden JPEG olarak kodlanır: EXIF (konum, cihaz bilgisi) silinir, boyut küçülür.
///  • Ad-soyad ve numara kırpıntıları istemciden alınmaz; sunucu orijinal görüntüden OMR ile kendisi üretir.
/// </summary>
public class ScanImageStore(StorageFolders folders, ILogger<ScanImageStore> logger)
{
    public const long MaxUploadBytes = 15 * 1024 * 1024;
    private const int StoredMaxSide = 2400;

    public string Root => folders.Scans;

    /// <summary>Yüklenen görüntünün içeriği; boş veya çok büyük dosya reddedilir.</summary>
    public static async Task<byte[]> ReadUploadAsync(UploadedFile file)
    {
        if (file.Length == 0) throw new OmrException("Boş dosya yüklendi.");
        if (file.Length > MaxUploadBytes) throw new OmrException("Görüntü en fazla 15 MB olabilir.");
        return await file.ReadAsync();
    }

    public static async Task<IReadOnlyList<byte[]>> ReadUploadsAsync(IEnumerable<UploadedFile> files)
    {
        var result = new List<byte[]>();
        foreach (var file in files) result.Add(await ReadUploadAsync(file));
        return result;
    }

    public async Task<StoredScan> SaveAsync(int examId, byte[] original, int optionCount, int bookletCount = 1)
    {
        var jpeg = ImageTools.ToJpeg(original, StoredMaxSide);

        OmrReadResult? omr = null;
        string? omrError = null;
        try
        {
            omr = OmrEngine.Read(jpeg, optionCount, bookletCount);
        }
        catch (OmrException ex)
        {
            omrError = ex.Message;
        }

        var imageId = await SaveRawAsync(examId, jpeg, omr?.NameImagePng, omr?.NumberImagePng);
        logger.LogInformation("Tarama görüntüsü kaydedildi: sınav {ExamId}, {ImageId}, OMR {Status}", examId, imageId, omr is null ? "başarısız" : "başarılı");
        return new StoredScan(imageId, $"{examId}/{imageId}.jpg", omr, omrError);
    }

    /// <summary>Önceden işlenmiş (yeniden kodlanmış) JPEG'i ve isteğe bağlı kimlik kırpıntılarını saklar; görüntü kimliğini döner.</summary>
    public async Task<string> SaveRawAsync(int examId, byte[] jpeg, byte[]? namePng, byte[]? numberPng)
    {
        var imageId = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(Root, examId.ToString());
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, imageId + ".jpg"), jpeg);
        if (namePng is not null) await File.WriteAllBytesAsync(Path.Combine(dir, imageId + "_ad.png"), namePng);
        if (numberPng is not null) await File.WriteAllBytesAsync(Path.Combine(dir, imageId + "_no.png"), numberPng);
        return imageId;
    }

    /// <summary>Hiçbir kâğıda bağlanmayacak görüntüyü (okunamayan kâğıt) kırpıntılarıyla birlikte siler.</summary>
    public void Delete(int examId, string imageId)
    {
        if (!IsValidId(imageId)) return;
        foreach (var suffix in new[] { ".jpg", "_ad.png", "_no.png" })
            File.Delete(Path.Combine(Root, examId.ToString(), imageId + suffix));
    }

    /// <summary>Virgülle ayrılmış görüntü kimliklerini doğrulanmış kayıt yollarına çevirir (geçersiz olanlar atlanır).</summary>
    public IReadOnlyList<string> ResolveRelativePaths(int examId, string? imageIds) =>
        (imageIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => ResolveRelativePath(examId, id))
            .OfType<string>()
            .ToList();

    /// <summary>Görüntü kimliğinin bu sınava ait ve diskte var olduğunu doğrular; ScanRecord.ImagePath değerini döner.</summary>
    public string? ResolveRelativePath(int examId, string? imageId)
    {
        if (!IsValidId(imageId)) return null;
        return File.Exists(Path.Combine(Root, examId.ToString(), imageId + ".jpg")) ? $"{examId}/{imageId}.jpg" : null;
    }

    public (string Path, string ContentType)? Open(int examId, string imageId, ScanImageKind kind)
    {
        if (!IsValidId(imageId)) return null;
        var (suffix, type) = kind switch
        {
            ScanImageKind.Name => ("_ad.png", "image/png"),
            ScanImageKind.Number => ("_no.png", "image/png"),
            _ => (".jpg", "image/jpeg")
        };
        var path = Path.Combine(Root, examId.ToString(), imageId + suffix);
        return File.Exists(path) ? (path, type) : null;
    }

    /// <summary>"12/abcd….jpg" biçimindeki kayıt yolundan görüntü kimliğini çıkarır.</summary>
    public static string? ImageIdFromPath(string? relativePath) =>
        relativePath is null ? null : Path.GetFileNameWithoutExtension(relativePath);

    // Yol geçişi (../) saldırılarına karşı yalnızca 32 karakterlik onaltılık GUID kabul edilir.
    internal static bool IsValidId(string? id) =>
        id is { Length: 32 } && id.All(Uri.IsHexDigit);
}

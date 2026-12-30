using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using OptikSinav.Client;

namespace OptikSinav.UI.Hosting;

/// <summary>
/// Android uygulamasının bu sunucudan dağıtılan sürümü: telefonlar yeni sürümü buradan öğrenir ve indirir. Dosyaları
/// Ayrı bir projede hazırlanır, masaüstü kurulumu sunucunun "android" klasörüne koyar. Klasör yoksa güncelleme de yoktur.
/// </summary>
public sealed class AndroidAppPackage(IConfiguration config, IWebHostEnvironment env, ILogger<AndroidAppPackage> logger)
{
    public const string ApkName = "OptikSinav.apk", InfoName = "surum.json";
    private const string ContentType = "application/vnd.android.package-archive";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _folder = Path.Combine(env.ContentRootPath, config["AndroidApp:Path"] ?? "android");

    /// <summary>Dağıtılan sürüm; dosyalar yoksa, okunamıyorsa veya birbirini tutmuyorsa null.</summary>
    public AndroidRelease? Find()
    {
        FileInfo info = new(Path.Combine(_folder, InfoName)), apk = new(Path.Combine(_folder, ApkName));
        if (!info.Exists || !apk.Exists) return null;
        try
        {
            if (JsonSerializer.Deserialize<AndroidRelease>(File.ReadAllText(info.FullName), Json) is { IsValid: true } release && release.Size == apk.Length)
                return release;
            logger.LogWarning("Android uygulaması dağıtılmıyor: {Info} ile {Apk} birbirini tutmuyor.", info.FullName, ApkName);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Android uygulaması dağıtılmıyor: {Info} okunamadı.", info.FullName);
        }
        return null;
    }

    /// <summary>Uygulama dosyası. Yarıda kalan indirme kaldığı yerden sürebilir; özet değiştiyse baştan başlar.</summary>
    public FileResult Download(AndroidRelease release) => new PhysicalFileResult(Path.GetFullPath(Path.Combine(_folder, ApkName)), ContentType)
    {
        FileDownloadName = $"OptikSinav-{release.Version}.apk",
        EnableRangeProcessing = true,
        EntityTag = new EntityTagHeaderValue($"\"{release.Sha256}\"")
    };
}

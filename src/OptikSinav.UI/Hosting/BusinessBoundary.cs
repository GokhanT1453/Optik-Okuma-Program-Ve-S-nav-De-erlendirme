using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using OptikSinav.BLL;

namespace OptikSinav.UI.Hosting;

/// <summary>İşlemi yapan kullanıcı, açık olan istekten.</summary>
public class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string? Id => accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
    public string? Name => accessor.HttpContext?.User.Identity?.Name;
    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
}

/// <summary>Şifreleme anahtarı veritabanında değil, çerezleri de koruyan ASP.NET Core anahtar deposundadır.</summary>
public class SecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("OptikSinav.EpostaSifresi");

    public string Protect(string text) => _protector.Protect(text);

    public string? Unprotect(string text)
    {
        try { return _protector.Unprotect(text); }
        catch (CryptographicException) { return null; }
    }
}

/// <summary>Web'e ait türlerin iş katmanındaki karşılıkları.</summary>
public static class BusinessBoundary
{
    /// <summary>Tarayıcının yüklediği dosya; hiç dosya seçilmediyse null.</summary>
    [return: NotNullIfNotNull(nameof(file))]
    public static UploadedFile? ToUpload(this IFormFile? file) => file is null ? null : new UploadedFile(file.FileName, file.Length, file.OpenReadStream);

    public static List<UploadedFile> ToUploads(this IEnumerable<IFormFile> files) => files.Select(f => f.ToUpload()).ToList();

    /// <summary>
    /// Varsayılan yer {içerik kökü}/App_Data. Üretimde "ScanStorage:Path", "TemplateStorage:Path" ve "FormTemplateStorage:Path" ile
    /// yedeklenen bir diske yönlendirilebilir.
    /// </summary>
    public static StorageFolders StorageFoldersOf(IConfiguration config, IHostEnvironment env)
    {
        string Folder(string section, string name) =>
            config[$"{section}:Path"] is { Length: > 0 } path ? path : Path.Combine(env.ContentRootPath, "App_Data", name);
        return new StorageFolders(Folder("ScanStorage", "scans"), Folder("TemplateStorage", "templates"), Folder("FormTemplateStorage", "form-templates"));
    }

    /// <summary>"Mail:PickupFolder" yalnızca deneme paketinde ve testlerde verilir; gerçek gönderim ayarı E-posta Ayarları sayfasındadır.</summary>
    public static MailOptions MailOptionsOf(IConfiguration config) =>
        new(config["Mail:PickupFolder"] is { Length: > 0 } folder ? Path.GetFullPath(folder) : null, TimeSpan.FromSeconds(config.GetValue("Mail:ResponseSeconds", 4.0)));
}

using Microsoft.EntityFrameworkCore;

namespace OptikSinav.BLL;

// İş katmanının ekranlardan (UI) aldığı bilgiler. Bu türler sayesinde servisler tarayıcıyı, oturumu ve sunucunun
// klasörlerini bilmez; Web isteği bu türlere çevirip verir.

/// <summary>Kullanıcının yüklediği dosya.</summary>
/// <param name="Name">Kullanıcının bilgisayarındaki adı.</param>
/// <param name="Open">İçeriği baştan okuyan yeni bir akış açar.</param>
public sealed record UploadedFile(string Name, long Length, Func<Stream> Open)
{
    public UploadedFile(string name, byte[] content) : this(name, content.Length, () => new MemoryStream(content, writable: false)) { }

    public async Task<byte[]> ReadAsync()
    {
        await using var stream = Open();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }
}

/// <summary>İşlemi yapan kullanıcı; işlem kaydına yazılır. Sunucunun kendi yaptığı işte hepsi null'dır.</summary>
public interface ICurrentUser
{
    string? Id { get; }
    string? Name { get; }
    string? IpAddress { get; }
}

/// <summary>Veritabanına açık yazılmaması gereken bir bilgiyi, yalnızca bu bilgisayarda çözülecek şekilde şifreler.</summary>
public interface ISecretProtector
{
    string Protect(string text);

    /// <returns>Çözülemiyorsa (ör. veritabanı başka bir bilgisayara taşındı) null.</returns>
    string? Unprotect(string text);
}

/// <summary>Kullanıcı dosyalarının klasörleri (appsettings: ScanStorage, TemplateStorage ve FormTemplateStorage).</summary>
/// <param name="Scans">Okutulan kâğıtların görüntüleri.</param>
/// <param name="QuestionPapers">Sınavların soru kâğıtları.</param>
/// <param name="FormTemplates">Tanıtılan boş optiklerin görüntüleri.</param>
public sealed record StorageFolders(string Scans, string QuestionPapers, string FormTemplates);

public static class ConcurrentEdit
{
    /// <summary>Kayıt, başka bir cihazdan aynı anda değiştirildiği için yazılamadı mı?</summary>
    public static bool Is(Exception ex) => ex is DbUpdateConcurrencyException;
}

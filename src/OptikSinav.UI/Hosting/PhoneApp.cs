using Microsoft.Extensions.Caching.Memory;
using OptikSinav.Client;

namespace OptikSinav.UI.Hosting;

/// <summary>
/// Android uygulaması sitenin sayfalarını kendi içinde gösterir (panel, raporlar, kontrol kuyruğu…). Sayfalar bunu
/// tarayıcı kimliğinden anlar ve uygulamada zaten bulunan menüyü ikinci kez çizmez.
/// </summary>
public static class PhoneApp
{
    public static bool IsPhoneApp(this HttpRequest request) =>
        request.Headers.UserAgent.ToString().Contains(AppBrowser.UserAgentMark, StringComparison.Ordinal);
}

/// <summary>
/// Form gönderimiyle (POST) üretilen dosyalar. Android'in gömülü tarayıcısı böyle bir dosyayı indiremez, yalnızca adresini
/// verir; bu yüzden uygulama için dosya kısa süre bellekte tutulur ve tahmin edilemeyen bir adresten (GET) indirilir.
/// Adres tek kullanımlık olamaz: önce gömülü tarayıcı açar, sonra uygulama aynı adresten indirir.
/// </summary>
public sealed class PhoneAppDownloads(IMemoryCache cache)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private sealed record Item(byte[] Content, string ContentType, string FileName, string? UserId);

    public string Keep(byte[] content, string contentType, string fileName, string? userId)
    {
        var key = Guid.NewGuid().ToString("N");
        cache.Set(CacheKey(key), new Item(content, contentType, fileName, userId), Lifetime);
        return key;
    }

    /// <summary>Dosyayı yalnızca üreten kullanıcıya verir.</summary>
    public (byte[] Content, string ContentType, string FileName)? Find(string? key, string? userId) =>
        key is not null && cache.Get<Item>(CacheKey(key)) is { } item && item.UserId == userId ? (item.Content, item.ContentType, item.FileName) : null;

    private static string CacheKey(string key) => "telefon-indirme:" + key;
}

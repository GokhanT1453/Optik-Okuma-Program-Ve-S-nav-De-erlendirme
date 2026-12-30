using System.Collections.Concurrent;
using OptikSinav.Omr;
using OptikSinav.Omr.PhotoPaper;

namespace OptikSinav.BLL.Freeform;

/// <summary>
/// Serbest sınav kâğıdının sunucudaki dosyaları (App_Data/templates/{sınavId}). Kamerayla kaydedilen sayfalar her kâğıtta
/// yeniden açılmasın diye son kullanılanlar bellekte tutulur; sayfa dosyası değişmez, değişen sayfa yeni adla yazılır.
/// </summary>
public class QuestionPaperStore(StorageFolders folders)
{
    private const int CachedPages = 8; // sayfa başına yaklaşık 10 MB

    private readonly ConcurrentDictionary<string, (PhotoPage Page, long Used)> _cache = new();
    private long _clock;

    public string Dir(int examId) => Path.Combine(folders.QuestionPapers, examId.ToString());

    public string PathOf(int examId, string file) => Path.Combine(Dir(examId), file);

    /// <summary>Düzleştirilmiş sayfayı saklar; dosya adını döner.</summary>
    public async Task<string> SaveAsync(int examId, byte[] jpeg)
    {
        var file = $"page-{Guid.NewGuid():N}.jpg";
        Directory.CreateDirectory(Dir(examId));
        await File.WriteAllBytesAsync(PathOf(examId, file), jpeg);
        return file;
    }

    public PhotoPage Load(int examId, string file)
    {
        var path = PathOf(examId, file);
        if (!_cache.TryGetValue(path, out var entry))
        {
            if (!File.Exists(path)) throw new OmrException("Kayıtlı soru kâğıdının sayfası sunucuda bulunamadı. Sayfayı yeniden çekip kaydedin.");
            entry.Page = PhotoPage.Load(File.ReadAllBytes(path));
        }
        _cache[path] = (entry.Page, Interlocked.Increment(ref _clock));
        foreach (var old in _cache.OrderByDescending(e => e.Value.Used).Skip(CachedPages)) _cache.TryRemove(old.Key, out _);
        return entry.Page;
    }

    public void Delete(int examId, string file)
    {
        _cache.TryRemove(PathOf(examId, file), out _);
        File.Delete(PathOf(examId, file));
    }
}

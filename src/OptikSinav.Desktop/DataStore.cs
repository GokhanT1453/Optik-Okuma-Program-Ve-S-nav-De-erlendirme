using System.IO;
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace OptikSinav.Desktop;

/// <summary>Bilgisayarda bulunan bir OptikSinav verisi: aktarma ekranında kullanıcıya tanıtmak için.</summary>
public sealed record DataSource(string DatabasePath, DateTime LastChange, int ExamCount)
{
    public string Folder => Path.GetDirectoryName(DatabasePath)!;

    /// <summary>Ekran okuyucuların listede okuduğu ad.</summary>
    public override string ToString() => $"{ExamCount} sınav, {Folder}";
}

public sealed class DataStoreException(string message) : Exception(message);

/// <summary>
/// Uygulamanın verisi: veritabanı (optiksinav.db) ve okutulan kâğıtlar ile şablonlar (App_Data). Program dosyalarından ayrı
/// klasörde durur; program güncellenince veya kaldırılınca silinmez. Buradaki işlemler sunucu KAPALIYKEN yapılır
/// (yedek alma dışında: SQLite'ın kendi yedekleme yolu açık veritabanında da tutarlı kopya verir).
/// </summary>
public sealed class DataStore(string root)
{
    private const string DatabaseName = "optiksinav.db";
    private const string FilesName = "App_Data";

    /// <summary>Aranırken girilmeyen klasörler: derleme çıktıları ve bu sınıfın kendi yedekleri.</summary>
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", "node_modules", ".git", ".vs", "wwwroot", "yedekler", "onceki" };

    public string Root { get; } = Path.GetFullPath(root);
    public string DatabasePath => Path.Combine(Root, DatabaseName);
    public string FilesPath => Path.Combine(Root, FilesName);
    public string LogPath => Path.Combine(Root, "gunluk");

    /// <summary>Telefonun https bağlantısı için üretilen sertifika. Bu bilgisayara özeldir; yedeğe ve aktarmaya girmez.</summary>
    public string PhoneCertificatePath => Path.Combine(Root, "telefon-https.pfx");
    public bool Exists => File.Exists(DatabasePath);

    /// <summary>Verilen klasörlerin içinde OptikSinav verisi arar; en son kullanılan önce gelir.</summary>
    public static List<DataSource> Find(IEnumerable<string> folders, int maxDepth = 5, CancellationToken ct = default)
    {
        var found = new Dictionary<string, DataSource>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Folder, int Depth)>(folders.Where(Directory.Exists).Select(f => (Path.GetFullPath(f), 0)));
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        while (queue.TryDequeue(out var item) && !ct.IsCancellationRequested)
        {
            var file = Path.Combine(item.Folder, DatabaseName);
            if (!found.ContainsKey(file) && Describe(file) is { } source) found[file] = source;
            if (item.Depth >= maxDepth) continue;
            try
            {
                foreach (var sub in new DirectoryInfo(item.Folder).EnumerateDirectories("*", options))
                    if (!SkippedFolders.Contains(sub.Name) && sub.LinkTarget is null) queue.Enqueue((sub.FullName, item.Depth + 1));
            }
            catch (IOException) { } // arama sırasında silinen klasör
        }
        return found.Values.OrderByDescending(s => s.LastChange).ToList();
    }

    /// <summary>
    /// Var olan veriyi bu uygulamaya KOPYALAR (kaynak değişmez). Kaynak: klasör, optiksinav.db dosyası veya bu uygulamanın
    /// aldığı yedek (.zip). Kopya sınanmadan eldeki veriye dokunulmaz; eldeki veri silinmez, "onceki" klasörüne taşınır.
    /// </summary>
    public void Import(string source)
    {
        var work = Path.Combine(Root, "gecici-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            if (File.Exists(source) && Path.GetExtension(source).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var unpacked = Path.Combine(work, "zip");
                try { ZipFile.ExtractToDirectory(source, unpacked); }
                catch (InvalidDataException) { throw new DataStoreException("Seçtiğiniz zip dosyası bozuk, açılamadı."); }
                source = unpacked;
            }
            var database = File.Exists(source) ? source : Find([source]).FirstOrDefault()?.DatabasePath;
            if (database is null || Describe(database) is null)
                throw new DataStoreException("Seçtiğiniz yerde OptikSinav verisi (optiksinav.db) bulunamadı.");

            var newDatabase = Path.Combine(work, DatabaseName);
            CopyDatabase(database, newDatabase);
            var newFiles = Path.Combine(work, FilesName);
            CopyFolder(Path.Combine(Path.GetDirectoryName(database)!, FilesName), newFiles);

            MoveCurrentAside();
            Directory.Move(newFiles, FilesPath);
            File.Move(newDatabase, DatabasePath); // en son: veritabanı yerindeyse aktarma tamamdır
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>Bütün verinin tek dosyalık yedeği. Uygulama çalışırken de alınabilir.</summary>
    public void Backup(string zipPath)
    {
        var copy = Path.Combine(Root, "gecici-" + Guid.NewGuid().ToString("N") + ".db");
        var partial = zipPath + ".tamamlanmadi";
        try
        {
            CopyDatabase(DatabasePath, copy);
            File.Delete(partial);
            using (var zip = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(copy, DatabaseName);
                if (Directory.Exists(FilesPath))
                    foreach (var file in Directory.EnumerateFiles(FilesPath, "*", SearchOption.AllDirectories)
                                 .Where(f => !f.StartsWith(Path.Combine(FilesPath, "bulk") + Path.DirectorySeparatorChar))) // toplu okutmanın geçici sayfaları
                        zip.CreateEntryFromFile(file, Path.GetRelativePath(Root, file).Replace('\\', '/'), CompressionLevel.Fastest);
            }
            File.Move(partial, zipPath, overwrite: true);
        }
        finally
        {
            File.Delete(copy);
            File.Delete(partial);
        }
    }

    private void MoveCurrentAside()
    {
        if (!Exists && !Directory.Exists(FilesPath)) return;
        var target = Directory.CreateDirectory(Path.Combine(Root, "onceki", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"))).FullName;
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            if (File.Exists(DatabasePath + suffix)) File.Move(DatabasePath + suffix, Path.Combine(target, DatabaseName + suffix));
        if (Directory.Exists(FilesPath)) Directory.Move(FilesPath, Path.Combine(target, FilesName));
    }

    /// <summary>Dosya gerçekten bir OptikSinav veritabanı mı? Değilse veya okunamıyorsa null.</summary>
    private static DataSource? Describe(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            using var c = OpenSource(file);
            using var q = c.CreateCommand();
            q.CommandText = "select count(*) from Exams";
            var exams = Convert.ToInt32(q.ExecuteScalar());
            var changed = new[] { file, file + "-wal" }.Where(File.Exists).Max(File.GetLastWriteTime);
            return new DataSource(file, changed, exams);
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static void CopyDatabase(string from, string to)
    {
        using var source = OpenSource(from);
        using var target = Open(to, SqliteOpenMode.ReadWriteCreate);
        source.BackupDatabase(target);
        using var check = target.CreateCommand();
        check.CommandText = "pragma quick_check";
        if (check.ExecuteScalar() as string != "ok") throw new DataStoreException("Veritabanı kopyalanamadı: dosya bozuk görünüyor.");
    }

    /// <summary>
    /// Kaynağı hiçbir iz bırakmadan açar. SQLite, WAL kipindeki bir veritabanını salt okunur açarken bile yanına "-wal" ve
    /// "-shm" dosyası oluşturur. "-wal" yoksa dosyayı o an kullanan da yoktur; "immutable" ile açılınca hiçbir şey yazılmaz.
    /// </summary>
    private static SqliteConnection OpenSource(string file)
    {
        var idle = IsWalMode(file) && !File.Exists(file + "-wal");
        return Open(idle ? new Uri(Path.GetFullPath(file)).AbsoluteUri + "?immutable=1" : file, SqliteOpenMode.ReadOnly);
    }

    /// <summary>Dosya başlığının 19. baytı: 2 ise WAL kipi (bkz. sqlite.org/fileformat).</summary>
    private static bool IsWalMode(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        s.Position = 18;
        return s.ReadByte() == 2;
    }

    private static SqliteConnection Open(string file, SqliteOpenMode mode)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = mode, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        if (!Directory.Exists(from)) return;
        foreach (var folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }
}

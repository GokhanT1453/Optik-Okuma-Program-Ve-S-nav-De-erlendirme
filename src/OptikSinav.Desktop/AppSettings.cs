using System.IO;
using System.Text.Json;

namespace OptikSinav.Desktop;

/// <summary>Uygulamanın hatırladığı ayarlar (veri klasöründeki ayarlar.json).</summary>
public sealed class AppSettings
{
    public const int DefaultPort = 5214;

    /// <summary>Deneme paketinin kapısı. Ayrıdır: asıl programın kapısına telefonlar ve internet tüneli bağlanabilir.</summary>
    public const int DemoPort = 5224;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private string _file = "";

    /// <summary>Sitenin kapısı. Doluysa o oturumda sıradaki boş kapı kullanılır, bu ayar değişmez.</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>Aynı ağdaki telefonlar bağlanabilsin mi? Kullanıcı açana kadar site yalnızca bu bilgisayardan görünür.</summary>
    public bool PhoneAccess { get; set; }

    /// <param name="defaultPort">Ayar dosyası yoksa veya kapısı geçersizse kullanılacak kapı.</param>
    public static AppSettings Load(string folder, int defaultPort = DefaultPort)
    {
        var file = Path.Combine(folder, "ayarlar.json");
        AppSettings? settings = null;
        try
        {
            if (File.Exists(file)) settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file));
        }
        catch (JsonException) { } // bozuk ayar dosyası programı açılmaz hale getirmesin
        settings ??= new AppSettings { Port = defaultPort };
        if (settings.Port is < 1024 or > 65000) settings.Port = defaultPort;
        settings._file = file;
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, JsonSerializer.Serialize(this, Json));
    }
}

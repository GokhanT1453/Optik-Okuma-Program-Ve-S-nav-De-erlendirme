using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Velopack;

namespace OptikSinav.Desktop;

/// <summary>
/// Programın başlangıcı. Aynı anda tek pencere açılır: simgeye ikinci kez basılırsa açık olan öne gelir (iki sunucu aynı
/// veritabanını kullanmasın). "--data KLASÖR" ile başka bir veri klasörü kullanılabilir (deneme, taşınabilir disk).
/// "--sqlserver BAĞLANTI" ile veritabanı SQL Server'da tutulur; tablolar ilk açılışta oluşturulur.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().Run(); // kurulum / kaldırma sırasında çağrılırsa işini yapıp programı kapatır

        // Deneme paketi: sunucunun yanında hazır hesapların ayarı vardır. Verisi asıl programınkinden ayrı tutulur ve
        // "hangi veriyle başlansın" sorulmaz.
        var isDemo = File.Exists(Path.Combine(AppContext.BaseDirectory, "server", "appsettings.Demo.json"));
        var sqlServer = Option(args, "--sqlserver");

        // Program klasöründen ayrı: güncelleme ve kaldırma veriyi silmez. OneDrive'a giden Belgeler özellikle seçilmedi.
        var data = new DataStore(Option(args, "--data") ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), isDemo ? "OptikSinavDemoVeri" : "OptikSinavVeri"));
        var name = "OptikSinav-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.Root.ToUpperInvariant())))[..16];
        using var single = new Mutex(initiallyOwned: true, name, out var isFirst);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-goster");
        if (!isFirst)
        {
            show.Set();
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/OptikSinav;component/Theme.xaml") });
        app.DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show("Beklenmeyen bir hata oluştu:\n\n" + e.Exception.Message, "Optik Sınav", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };

        if (!data.Exists && !isDemo && sqlServer is null && new WelcomeWindow(data).ShowDialog() != true) return;

        var window = new MainWindow(data, AppSettings.Load(data.Root, isDemo ? AppSettings.DemoPort : AppSettings.DefaultPort), sqlServer);
        var waiting = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(window.BringToFront), null, Timeout.Infinite, executeOnlyOnce: false);
        app.Run(window);
        waiting.Unregister(null);
    }

    private static string? Option(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}

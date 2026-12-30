using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace OptikSinav.Desktop;

/// <summary>Ana pencere: sunucuyu başlatır, siteyi gösterir; telefon bağlantısı ve yedek işlemleri üst çubuktadır.</summary>
public partial class MainWindow : GlassWindow
{
    private readonly DataStore _data;
    private readonly AppSettings _settings;
    private readonly ServerProcess _server;
    private readonly bool _onSqlServer;
    private bool _webReady;
    private bool _closing;

    public MainWindow(DataStore data, AppSettings settings, string? sqlServer = null)
    {
        InitializeComponent();
        _data = data;
        _settings = settings;
        _server = new ServerProcess(Path.Combine(AppContext.BaseDirectory, "server"), data, sqlServer);
        _onSqlServer = sqlServer is not null;
        BackupItem.IsEnabled = ImportItem.IsEnabled = !_onSqlServer; // yedek SQL Server'ın kendi araçlarıyla alınır
        _server.Crashed += () => Dispatcher.BeginInvoke(() =>
            ShowProblem("Sunucu beklenmedik şekilde kapandı", "Kaydedilmiş verileriniz duruyor. Yeniden deneyin; tekrarlanırsa günlüğe bakın."));
        Loaded += async (_, _) => await StartAsync();
        Closing += OnClosing;
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Topmost = true; // Windows arka plandaki pencerenin öne gelmesini engelleyebiliyor
        Activate();
        Topmost = false;
    }

    // ------------------------------------------------------------------ Sunucu ve site

    private async Task StartAsync()
    {
        ShowWaiting("Optik Sınav açılıyor…", "İlk açılış biraz daha uzun sürebilir.");
        try
        {
            await _server.StartAsync(_settings.Port, _settings.PhoneAccess);
        }
        catch (Exception e)
        {
            if (!_closing) ShowProblem("Program açılamadı", e.Message);
            return;
        }
        if (_closing) return; // açılırken kapatıldı
        UpdatePhoneButton();

        try
        {
            if (!_webReady) await PrepareWebAsync();
            if (!_closing) Web.CoreWebView2.Navigate(_server.Address.ToString());
        }
        catch (Exception) when (_closing) { }
        catch (WebView2RuntimeNotFoundException)
        {
            // Windows 10'un eski kurulumlarında bulunmayabilir: site çalışıyor, tarayıcıda açılır.
            Open(_server.Address.ToString());
            ShowProblem("Site tarayıcınızda açıldı", "Bu bilgisayarda Microsoft Edge WebView2 bulunmadığı için site bu pencerede gösterilemiyor. "
                                                     + "Siteyi kullandığınız sürece bu pencereyi kapatmayın.");
            PhoneButton.IsEnabled = true;
        }
    }

    private async Task PrepareWebAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_data.Root, "tarayici"));
        await Web.EnsureCoreWebView2Async(environment);
        var core = Web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false; // okul bilgisayarında şifre kalmasın
        core.Settings.IsGeneralAutofillEnabled = false;
        core.HistoryChanged += (_, _) => BackButton.IsEnabled = core.CanGoBack;
        core.NavigationStarting += (_, e) =>
        {
            if (IsOurs(e.Uri)) return;
            e.Cancel = true; // dış bağlantı programın penceresinde değil, tarayıcıda açılır
            Open(e.Uri);
        };
        core.NewWindowRequested += OnNewWindow;
        core.NavigationCompleted += (_, e) =>
        {
            if (!_server.IsRunning || Cover.Visibility != Visibility.Visible) return;
            if (e.IsSuccess || e.HttpStatusCode > 0) ShowSite(); // hata sayfası da sitenin kendi sayfasıdır
            else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                ShowProblem("Site açılamadı", $"Ayrıntı: {e.WebErrorStatus}. Yeniden deneyin; tekrarlanırsa günlüğe bakın.");
        };
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload();
        };
        _webReady = true;
    }

    /// <summary>
    /// "Yeni sekmede aç" bağlantıları (ör. kâğıt fotoğrafı). WebView2'nin kendi açtığı pencere program kapanınca açık kaldığı
    /// için sayfa programın kendi penceresinde gösterilir. Dış bağlantılar tarayıcıya gider.
    /// </summary>
    private async void OnNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!IsOurs(e.Uri))
        {
            Open(e.Uri);
            return;
        }
        using var deferral = e.GetDeferral();
        var view = new WebView2();
        var window = new GlassWindow
        {
            Title = Title, Icon = Icon, Content = view, Owner = this,
            Width = 1000, Height = 800, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.Closed += (_, _) => view.Dispose();
        window.Show();
        await view.EnsureCoreWebView2Async(Web.CoreWebView2.Environment);
        view.CoreWebView2.Settings.AreDevToolsEnabled = false;
        view.CoreWebView2.NewWindowRequested += OnNewWindow;
        view.CoreWebView2.WindowCloseRequested += (_, _) => window.Close();
        e.NewWindow = view.CoreWebView2;
    }

    private bool IsOurs(string address) =>
        !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is "about" or "blob" or "data"
        || (uri.IsLoopback && uri.Port == _server.Port);

    /// <summary>Sunucuyu durdurup işi yapar ve yeniden başlatır (telefon erişimi, veri yükleme).</summary>
    private async Task WithServerStoppedAsync(string title, Func<Task> work)
    {
        ShowWaiting(title, "Lütfen programı kapatmayın.");
        await _server.StopAsync();
        try
        {
            await work();
        }
        catch (Exception e)
        {
            MessageWindow.Warn(this, e.Message);
        }
        await StartAsync();
    }

    // ------------------------------------------------------------------ Görünüm

    private void ShowWaiting(string title, string text) => SetCover(title, text, waiting: true);

    private void ShowProblem(string title, string text) => SetCover(title, text, waiting: false);

    private void SetCover(string title, string text, bool waiting)
    {
        (CoverTitle.Text, CoverText.Text) = (title, text);
        CoverProgress.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        CoverButtons.Visibility = waiting ? Visibility.Collapsed : Visibility.Visible;
        Cover.Visibility = Visibility.Visible;
        Web.Visibility = Visibility.Hidden; // WebView2 her zaman en üstte çizilir; gizlenmezse kapak görünmez
        BackButton.IsEnabled = RefreshButton.IsEnabled = PhoneButton.IsEnabled = MenuButton.IsEnabled = false;
        if (!waiting) MenuButton.IsEnabled = true;
    }

    private void ShowSite()
    {
        Cover.Visibility = Visibility.Collapsed;
        Web.Visibility = Visibility.Visible;
        BackButton.IsEnabled = Web.CoreWebView2.CanGoBack;
        RefreshButton.IsEnabled = PhoneButton.IsEnabled = MenuButton.IsEnabled = true;
    }

    private void UpdatePhoneButton()
    {
        PhoneText.Text = _server.PhoneAccess ? "Telefon bağlantısı açık" : "Telefonu bağla";
        PhoneButton.ToolTip = _server.PhoneAccess
            ? "Aynı ağdaki telefonlar siteye girebilir. Adres ve kapatma için tıklayın."
            : "Site şu an yalnızca bu bilgisayardan açılıyor.";
    }

    // ------------------------------------------------------------------ Düğmeler

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (Web.CoreWebView2.CanGoBack) Web.CoreWebView2.GoBack();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Web.CoreWebView2.Reload();

    private async void OnRetry(object sender, RoutedEventArgs e)
    {
        await _server.StopAsync();
        await StartAsync();
    }

    private void OnMenu(object sender, RoutedEventArgs e)
    {
        MenuButton.ContextMenu!.PlacementTarget = MenuButton;
        MenuButton.ContextMenu.IsOpen = true;
    }

    private async void OnPhone(object sender, RoutedEventArgs e)
    {
        var window = new PhoneWindow(_server.PhoneAccess, _server.Port, _settings.Port) { Owner = this };
        window.ShowDialog();
        if (window.RequestedAccess is not { } access) return;

        await WithServerStoppedAsync(access ? "Telefon bağlantısı açılıyor…" : "Telefon bağlantısı kapatılıyor…", () =>
        {
            _settings.PhoneAccess = access;
            _settings.Save();
            return Task.CompletedTask;
        });
        if (access && _server.IsRunning) new PhoneWindow(true, _server.Port, _settings.Port) { Owner = this }.ShowDialog();
    }

    private async void OnBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Yedeği nereye kaydedelim?", Filter = "Optik Sınav yedeği (*.zip)|*.zip",
            FileName = $"OptikSinav-yedek-{DateTime.Now:yyyy-MM-dd}.zip"
        };
        if (dialog.ShowDialog(this) != true) return;
        IsEnabled = false;
        try
        {
            await Task.Run(() => _data.Backup(dialog.FileName));
            MessageWindow.Info(this, "Yedek alındı", $"{dialog.FileName}\n\nİçinde öğrenci bilgileri ve kâğıt fotoğrafları var; güvenli bir yerde saklayın.");
        }
        catch (Exception ex)
        {
            MessageWindow.Warn(this, "Yedek alınamadı: " + ex.Message);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var chooser = new WelcomeWindow(_data, replacing: true) { Owner = this };
        if (chooser.ShowDialog() != true || chooser.SelectedSource is not { } source) return;
        await WithServerStoppedAsync("Veriler yükleniyor…", () => Task.Run(() => _data.Import(source)));
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) => Open(_data.Root);

    private void OnOpenLog(object sender, RoutedEventArgs e) => Open(File.Exists(_server.LogFile) ? _server.LogFile : _data.Root);

    private void OnOpenBrowser(object sender, RoutedEventArgs e) => Open(_server.Address.ToString());

    private void OnAbout(object sender, RoutedEventArgs e) =>
        MessageWindow.Info(this, "Program hakkında", $"Optik Sınav {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}\nSınav Sonuç ve Analiz Portalı\n\n"
                                                      + $"Veritabanı: {(_onSqlServer ? "SQL Server" : "SQLite")}\nVerileriniz: {_data.Root}\nBu bilgisayardaki adres: {_server.Address}");

    /// <summary>Klasör, dosya veya web adresini Windows'un kendi programıyla açar.</summary>
    private static void Open(string target)
    {
        var isWeb = Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";
        if (!isWeb && !File.Exists(target) && !Directory.Exists(target)) return;
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true; // önce sunucu düzgün kapansın
        _closing = true;
        foreach (Window window in OwnedWindows) window.Close();
        Hide();
        Web.Dispose();
        try { await _server.StopAsync(); }
        finally { Application.Current.Shutdown(); }
    }
}

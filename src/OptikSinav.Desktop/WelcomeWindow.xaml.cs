using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace OptikSinav.Desktop;

/// <summary>
/// Hangi veriyle çalışılacağını sorar. İlk açılışta seçilen veriyi kendisi kopyalar (veya boş başlatır); sonradan
/// "veri yükle" ile açıldığında (replacing) yalnızca seçimi döndürür, çünkü önce sunucunun durması gerekir.
/// </summary>
public partial class WelcomeWindow : GlassWindow
{
    private readonly DataStore _data;
    private readonly bool _replacing;
    private readonly CancellationTokenSource _search = new();
    private bool _busy;

    /// <summary>Kullanıcının seçtiği klasör, veritabanı veya yedek dosyası.</summary>
    public string? SelectedSource { get; private set; }

    public WelcomeWindow(DataStore data, bool replacing = false)
    {
        InitializeComponent();
        _data = data;
        _replacing = replacing;
        if (replacing)
        {
            Heading.Text = "Veri yükle";
            Intro.Text = "Yüklemek istediğiniz veriyi seçin. Seçtiğiniz dosyalar değişmez, bu programa kopyalanır.";
            Note.Text = "Programdaki şimdiki verileriniz listeden kalkar ama silinmez: veri klasöründeki \"onceki\" klasörüne taşınır.";
            EmptyButton.Content = "Vazgeç";
            EmptyButton.IsCancel = true;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            Intro.Text = "Sistemi daha önce bu bilgisayarda kullandıysanız sınavlarınızı bu programa kopyalayabilirsiniz. Asıl dosyalar değişmez.";
            Note.Text = "Kopyaladıktan sonra yeni sınavları hep bu programdan girin: burada yaptıklarınız eski klasöre yazılmaz.";
        }
        Loaded += async (_, _) => await SearchAsync();
        Closing += OnClosing;
    }

    private async Task SearchAsync()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] folders =
        [
            Path.Combine(home, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(home, "source")
        ];
        var found = await Task.Run(() => DataStore.Find(folders, ct: _search.Token));
        if (_search.IsCancellationRequested) return;
        Sources.ItemsSource = found;
        if (found.Count > 0)
        {
            ListMessage.Visibility = Visibility.Collapsed;
            Sources.SelectedIndex = 0;
        }
        else
        {
            ListMessage.Text = _replacing
                ? "Bilinen klasörlerde veri bulunamadı. Aşağıdan klasör veya yedek dosyası seçin."
                : "Eski veri bulunamadı. İlk kez kullanıyorsanız \"Boş başla\"ya basın.";
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UseButton.IsEnabled = Sources.SelectedItem is not null && !_busy;

    private async void OnUseSelected(object sender, RoutedEventArgs e)
    {
        if (Sources.SelectedItem is DataSource source) await UseAsync(source.DatabasePath);
    }

    private async void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "OptikSinav klasörünü seçin" };
        if (dialog.ShowDialog(this) == true) await UseAsync(dialog.FolderName);
    }

    private async void OnChooseBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Yedek dosyasını seçin", Filter = "Optik Sınav yedeği (*.zip;*.db)|*.zip;*.db" };
        if (dialog.ShowDialog(this) == true) await UseAsync(dialog.FileName);
    }

    private void OnEmpty(object sender, RoutedEventArgs e) => DialogResult = !_replacing;

    private async Task UseAsync(string source)
    {
        if (_busy) return;
        if (!_replacing)
        {
            SetBusy(true);
            try
            {
                await Task.Run(() => _data.Import(source));
            }
            catch (Exception e)
            {
                SetBusy(false);
                MessageWindow.Warn(this, e.Message);
                return;
            }
            SetBusy(false);
        }
        SelectedSource = source;
        DialogResult = true;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        FolderButton.IsEnabled = BackupButton.IsEnabled = EmptyButton.IsEnabled = Sources.IsEnabled = !busy;
        UseButton.IsEnabled = !busy && Sources.SelectedItem is not null;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_busy) e.Cancel = true; // kopyalama yarıda kalmasın
        else _search.Cancel();
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.QrCode;

namespace OptikSinav.Desktop;

/// <summary>Telefonun bağlanacağı adresi ve karekodunu gösterir; ağa açma ve kapatma buradan istenir.</summary>
public partial class PhoneWindow : GlassWindow
{
    /// <summary>Kullanıcı bağlantıyı açmak (true) veya kapatmak (false) istedi; null ise değişiklik yok.</summary>
    public bool? RequestedAccess { get; private set; }

    public PhoneWindow(bool isOn, int port, int usualPort)
    {
        InitializeComponent();
        OffPanel.Visibility = isOn ? Visibility.Collapsed : Visibility.Visible;
        OnPanel.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
        if (!isOn) return;

        var ip = LocalNetwork.Address();
        AddressPanel.Visibility = ip is null ? Visibility.Collapsed : Visibility.Visible;
        NoNetwork.Visibility = ip is null ? Visibility.Visible : Visibility.Collapsed;
        if (ip is null) return;

        var address = $"http://{ip}:{port}";
        AddressBox.Text = address;
        Qr.Source = QrImage(address);
        PortNote.Visibility = port == usualPort ? Visibility.Collapsed : Visibility.Visible;
        PortNote.Text = $"{usualPort} numaralı kapı başka bir programda olduğu için adres bu kez {port} ile bitiyor "
                        + "(sistem terminalden de açık olabilir). Telefonda kayıtlı eski adres bu programa bağlanmaz.";
    }

    private static BitmapSource QrImage(string text)
    {
        var qr = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0);
        var stride = qr.Width;
        var pixels = new byte[stride * qr.Height];
        for (var y = 0; y < qr.Height; y++)
            for (var x = 0; x < qr.Width; x++)
                pixels[y * stride + x] = qr[x, y] ? (byte)0 : (byte)255;
        return BitmapSource.Create(qr.Width, qr.Height, 96, 96, PixelFormats.Gray8, null, pixels, stride);
    }

    private void OnTurnOn(object sender, RoutedEventArgs e) => Finish(true);

    private void OnTurnOff(object sender, RoutedEventArgs e) => Finish(false);

    private void Finish(bool access)
    {
        RequestedAccess = access;
        DialogResult = true;
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(AddressBox.Text);
            CopyButton.Content = "Kopyalandı";
        }
        catch (COMException) { } // pano o an başka bir programda; adres ekranda duruyor
    }
}

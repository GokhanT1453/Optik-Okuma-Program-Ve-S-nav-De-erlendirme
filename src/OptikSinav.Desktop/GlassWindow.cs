using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace OptikSinav.Desktop;

/// <summary>
/// Saydam başlık çubuklu pencere; programın bütün pencereleri bundan türer, görünümü Theme.xaml'dedir. Windows 11'de çubuğun
/// arkasındaki masaüstü bulanık görünür. Daha eski Windows'ta ve yüksek karşıtlık modunda çubuk düz açık mavi olur.
/// </summary>
public class GlassWindow : Window
{
    private const double BarHeight = 44;
    private const double ResizeEdge = 6;

    public static readonly DependencyProperty TitleBarProperty = DependencyProperty.Register(
        nameof(TitleBar), typeof(object), typeof(GlassWindow), new PropertyMetadata(null, OnTitleBarChanged));

    public static readonly DependencyProperty IsGlassProperty = DependencyProperty.Register(
        nameof(IsGlass), typeof(bool), typeof(GlassWindow), new PropertyMetadata(false));

    public static readonly DependencyProperty BarPaddingProperty = DependencyProperty.Register(
        nameof(BarPadding), typeof(Thickness), typeof(GlassWindow), new PropertyMetadata(default(Thickness)));

    public static readonly DependencyProperty IsMaximizeHotProperty = DependencyProperty.Register(
        nameof(IsMaximizeHot), typeof(bool), typeof(GlassWindow), new PropertyMetadata(false));

    private WindowChrome? _chrome;

    public GlassWindow()
    {
        SetResourceReference(StyleProperty, typeof(GlassWindow)); // türetilen pencereler ortak görünümü kendiliğinden almaz
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => Close()));
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => WindowState = WindowState.Minimized));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => ToggleMaximized()));
    }

    /// <summary>Başlık ile pencere düğmeleri arasına konan öğeler (ana penceredeki düğmeler).</summary>
    public object? TitleBar
    {
        get => GetValue(TitleBarProperty);
        set => SetValue(TitleBarProperty, value);
    }

    /// <summary>Çubuk saydam çizilebiliyor mu?</summary>
    public bool IsGlass
    {
        get => (bool)GetValue(IsGlassProperty);
        private set => SetValue(IsGlassProperty, value);
    }

    /// <summary>Ekranı kaplayan pencerenin üst kenarı ekranın dışında kalır; çubuk o kadar aşağıdan başlar.</summary>
    public Thickness BarPadding
    {
        get => (Thickness)GetValue(BarPaddingProperty);
        private set => SetValue(BarPaddingProperty, value);
    }

    /// <summary>Fare ekranı kapla düğmesinin üzerinde mi? (Bu düğmenin fare olayları WPF'e değil Windows'a gider.)</summary>
    public bool IsMaximizeHot
    {
        get => (bool)GetValue(IsMaximizeHotProperty);
        private set => SetValue(IsMaximizeHotProperty, value);
    }

    // "ElementName" ile bağlanan öğeler pencerenin adlarını bulabilsin diye çubuk mantıksal ağaca da eklenir.
    private static void OnTitleBarChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var window = (GlassWindow)d;
        if (e.OldValue is not null) window.RemoveLogicalChild(e.OldValue);
        if (e.NewValue is not null) window.AddLogicalChild(e.NewValue);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(handle)!;

        IsGlass = TryEnableGlass(handle);
        if (IsGlass) source.CompositionTarget!.BackgroundColor = Colors.Transparent;

        _chrome = new WindowChrome
        {
            CaptionHeight = BarHeight - ResizeEdge,
            ResizeBorderThickness = new Thickness(ResizeMode == ResizeMode.NoResize ? 0 : ResizeEdge),
            GlassFrameThickness = new Thickness(-1),
            CornerRadius = default,
            UseAeroCaptionButtons = false,
            // Yan ve alt kenarlar Windows'ta kalır: WebView2 o kenarları örttüğü için pencere yoksa boyutlandırılamaz.
            NonClientFrameEdges = NonClientFrameEdges.Left | NonClientFrameEdges.Right | NonClientFrameEdges.Bottom
        };
        WindowChrome.SetWindowChrome(this, _chrome);
        source.AddHook(OnMessage); // WindowChrome'dan sonra eklenen önce çağrılır
        HideSystemButtons(handle);
        FitToState();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        // WPF içeriğe göre boyutlanan pencerede kaldırılan başlık çubuğunu da hesaba katar; bir kez daha ölçülünce düzelir.
        if (SizeToContent == SizeToContent.Manual) return;
        var size = SizeToContent;
        SizeToContent = SizeToContent.Manual;
        SizeToContent = size;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        FitToState();
    }

    private void FitToState()
    {
        if (_chrome is null) return;
        var hidden = WindowState == WindowState.Maximized ? HiddenEdge() : 0;
        BarPadding = new Thickness(0, hidden, 0, 0);
        _chrome.CaptionHeight = BarHeight - ResizeEdge + hidden;
    }

    private double HiddenEdge()
    {
        const int sizeFrame = 33, paddedBorder = 92;
        var dpi = (uint)Math.Round(VisualTreeHelper.GetDpi(this).PixelsPerInchY);
        return (GetSystemMetricsForDpi(sizeFrame, dpi) + GetSystemMetricsForDpi(paddedBorder, dpi)) * 96.0 / dpi;
    }

    private void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// Ekranı kapla düğmesini Windows'a "gerçek" düğme olarak tanıtır; Windows 11'in pencere yerleştirme menüsü ancak böyle açılır.
    /// Ayrıca başka programa geçilince Windows'un camı kapatmasını önler.
    /// </summary>
    private IntPtr OnMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int hitTest = 0x84, activateFrame = 0x86, mouseMove = 0xA0, leftDown = 0xA1, leftUp = 0xA2, mouseLeave = 0x2A2, maximizeButton = 9;
        switch (message)
        {
            case hitTest when IsOverMaximizeButton(lParam):
                handled = true;
                return maximizeButton;
            case activateFrame when IsGlass:
                handled = true;
                return DefWindowProc(handle, message, 1, -1);
            case mouseMove:
                IsMaximizeHot = wParam == maximizeButton;
                break;
            case mouseLeave:
                IsMaximizeHot = false;
                break;
            case leftDown when wParam == maximizeButton:
                handled = true;
                break;
            case leftUp when wParam == maximizeButton:
                handled = true;
                IsMaximizeHot = false;
                ToggleMaximized();
                break;
        }
        return IntPtr.Zero;
    }

    private bool IsOverMaximizeButton(IntPtr position)
    {
        if (GetTemplateChild("MaximizeButton") is not Button { IsVisible: true } button) return false;
        var packed = position.ToInt64();
        var point = button.PointFromScreen(new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF)));
        return new Rect(button.RenderSize).Contains(point);
    }

    private static bool TryEnableGlass(IntPtr handle)
    {
        const int useDarkMode = 20, backdropType = 38, acrylic = 3;
        if (SystemParameters.HighContrast || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return false;
        Set(handle, useDarkMode, 0); // Windows koyu temadayken de açık mavi kalsın; yazılar lacivert
        return Set(handle, backdropType, acrylic) == 0;

        static int Set(IntPtr handle, int attribute, int value) => DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
    }

    /// <summary>Windows'un kendi pencere düğmeleri saydam çubuğun altından görünmesin.</summary>
    private static void HideSystemButtons(IntPtr handle)
    {
        const int style = -16;
        const long systemMenu = 0x80000;
        SetWindowLongPtr(handle, style, (IntPtr)(GetWindowLongPtr(handle, style).ToInt64() & ~systemMenu));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}

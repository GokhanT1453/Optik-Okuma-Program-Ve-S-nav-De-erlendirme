using System.Media;
using System.Windows;
using System.Windows.Media;

namespace OptikSinav.Desktop;

/// <summary>Programın bilgi ve uyarı penceresi; Windows'un ileti kutusu yerine kullanılır, başlık çubuğu diğer pencerelerle aynıdır.</summary>
public partial class MessageWindow : GlassWindow
{
    private MessageWindow(string title, string text, bool warning)
    {
        InitializeComponent();
        Title = title;
        Message.Text = text;
        Symbol.Text = warning ? "\uE7BA" : "\uE946";
        Symbol.Foreground = (Brush)FindResource(warning ? "Amber" : "Blue");
        if (warning) Loaded += (_, _) => SystemSounds.Exclamation.Play();
    }

    public static void Info(Window owner, string title, string text) => new MessageWindow(title, text, warning: false) { Owner = owner }.ShowDialog();

    public static void Warn(Window owner, string text) => new MessageWindow("Optik Sınav", text, warning: true) { Owner = owner }.ShowDialog();
}

using OptikSinav.Omr.Templates;

namespace OptikSinav.Omr.PhotoPaper;

/// <summary>
/// Kamerayla kaydedilmiş BOŞ soru kâğıdının bir sayfası: düzleştirilmiş görüntü ve basılı mürekkep maskesi.
/// Öğrenci kâğıtları bu görüntüdeki baskıya göre tanınır ve hizalanır; karekod veya köşe işareti gerekmez.
/// Ölçüler mm'dir (A4 dışındaki kâğıtlarda kısa kenar 210 mm sayılır).
/// </summary>
public sealed class PhotoPage
{
    /// <summary>Düzleştirilmiş görüntünün çözünürlüğü (piksel/mm).</summary>
    public const int Px = 8;

    private const double A4Ratio = 297.0 / 210;
    private PrintAligner.Print? _print;

    public GrayImage Image { get; }
    public bool[] Ink { get; }
    public double Width => (double)Image.Width / Px;
    public double Height => (double)Image.Height / Px;

    internal PrintAligner.Print Print => _print ??= new PrintAligner.Print(Image);

    public PhotoPage(GrayImage image)
    {
        Image = image;
        Ink = image.AdaptiveThreshold(15 * Px | 1);
    }

    /// <summary>Saklanan sayfa görüntüsünden (<see cref="Flatten"/> çıktısı).</summary>
    public static PhotoPage Load(byte[] jpeg) => new(GrayImage.Decode(jpeg, maxSide: 4000));

    /// <summary>
    /// Boş kâğıdın fotoğrafını düzleştirir ve ekranda gösterilecek renkli JPEG'i döner. Kâğıdın kenarları bulunamazsa
    /// (tarama, açık renkli masa) fotoğrafın tamamı sayfa sayılır.
    /// </summary>
    public static byte[] Flatten(byte[] photo)
    {
        var channels = GrayImage.DecodeChannels(photo, 2400);
        var c = AnchorDetector.Detect(channels.Luma, AnchorMode.PaperCorners);

        double Side(int a, int b) => Math.Sqrt(Math.Pow(c[a].X - c[b].X, 2) + Math.Pow(c[a].Y - c[b].Y, 2));
        var aspect = (Side(0, 3) + Side(1, 2)) / (Side(0, 1) + Side(3, 2)); // yükseklik / genişlik
        // Oran A4'e yakınsa tam A4 kabul edilir (perspektif ölçüm hatasını giderir).
        var (w, h) = Math.Abs(aspect - A4Ratio) < 0.1 ? (210.0, 297.0)
            : Math.Abs(aspect - 1 / A4Ratio) < 0.05 ? (297.0, 210.0)
            : aspect >= 1 ? (210.0, 210.0 * Math.Min(aspect, 2)) : (210.0 / Math.Max(aspect, 0.5), 210.0);

        int width = (int)Math.Round(w * Px), height = (int)Math.Round(h * Px);
        return channels.WarpToJpeg(Homography.FromPoints([new(0, 0), new(width, 0), new(width, height), new(0, height)], c), width, height, 90);
    }

    /// <summary>
    /// Fotoğrafı düzleştirir, yönünü düzeltir ve şıkları arar. Kâğıt yan veya ters çekildiyse şıkların bulunduğu yön seçilir.
    /// </summary>
    public static (byte[] Jpeg, PhotoPage Page, IReadOnlyList<FoundQuestion> Questions) Register(byte[] photo, int optionCount)
    {
        var jpeg = Flatten(photo);
        var page = Load(jpeg);
        var questions = OptionFinder.Find(page, optionCount);
        if (questions.Count >= 2) return (jpeg, page, questions);

        foreach (var turns in new[] { 2, 1, 3 })
        {
            var turned = ImageTools.Rotate(jpeg, turns);
            var turnedPage = Load(turned);
            var found = OptionFinder.Find(turnedPage, optionCount);
            if (found.Count > Math.Max(1, questions.Count)) return (turned, turnedPage, found);
        }
        return (jpeg, page, questions);
    }

    /// <summary>Sayfadaki sorular, okuma sırasıyla.</summary>
    public IReadOnlyList<FoundQuestion> FindQuestions(int optionCount) => OptionFinder.Find(this, optionCount);

    /// <summary>Dokunulan yerdeki harfin kutusu ("A)" gibi yanındaki parantezle birlikte); yakında yazı yoksa null.</summary>
    public RectMm? Snap(double x, double y) => OptionFinder.Snap(this, x, y);

    /// <summary>Şıkkın üstünde, <paramref name="from"/> mm'nin altında basılı soru numaraları; yakından uzağa.</summary>
    public IReadOnlyList<int> NumbersAbove(RectMm option, double from = 0) => OptionFinder.NumbersAbove(this, option, from);

    /// <summary>Fotoğraftan bu sayfanın düzlemine düzleştirilmiş görüntü.</summary>
    internal GrayImage Warp(GrayImage photo, Homography h)
    {
        int w = Image.Width, height = Image.Height;
        var pixels = new byte[w * height];
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var (u, v) = h.Map(x + 0.5, y + 0.5);
                pixels[y * w + x] = photo.SampleBilinear(u - 0.5, v - 0.5);
            }
        });
        return new GrayImage(w, height, pixels);
    }
}

/// <summary>Sayfada bulunan bir soru: şık harfleri ve yerleri (mm), A'dan başlayarak.</summary>
/// <param name="Number">Kâğıtta basılı soru numarası; okunamadıysa null.</param>
public sealed record FoundQuestion(IReadOnlyList<FoundOption> Options, int? Number = null);

public sealed record FoundOption(char Letter, RectMm Box);

using SkiaSharp;

namespace OptikSinav.Omr;

/// <summary>8 bit gri tonlamalı görüntü. Tüm OMR işlemleri bu yapı üzerinde, platformdan bağımsız C# ile yapılır.</summary>
public sealed class GrayImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public GrayImage(int width, int height, byte[] pixels)
    {
        if (pixels.Length != width * height) throw new ArgumentException("Piksel sayısı boyutlarla uyuşmuyor.");
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public byte this[int x, int y] => Pixels[y * Width + x];

    /// <summary>
    /// Görüntüyü çözer ve gri tona çevirir. Telefon fotoğrafları (12+ MP) uzun kenarı <paramref name="maxSide"/>
    /// pikseli geçmeyecek şekilde küçültülür; OMR için bu çözünürlük fazlasıyla yeterlidir ve bellek/süre kazandırır.
    /// </summary>
    public static GrayImage Decode(byte[] data, int maxSide = 2000)
    {
        using var bitmap = DecodeBitmap(data, maxSide);
        return FromRgba(bitmap);
    }

    /// <summary>
    /// Görüntüyü parlaklık ve ayrı renk kanalları olarak çözer. Renkli baskılı optik formlarda (pembe, kırmızı, mavi)
    /// basılı yuvarlaklar bir kanalda neredeyse kaybolurken kurşun kalem izi her kanalda koyu kalır;
    /// "baskı ayıklama" bu kanal seçilerek yapılır.
    /// </summary>
    public static ColorChannels DecodeChannels(byte[] data, int maxSide = 2000)
    {
        using var bitmap = DecodeBitmap(data, maxSide);
        var span = bitmap.GetPixelSpan();
        var n = bitmap.Width * bitmap.Height;
        byte[] luma = new byte[n], r = new byte[n], g = new byte[n], b = new byte[n];
        for (int i = 0, p = 0; i < n; i++, p += 4)
        {
            r[i] = span[p];
            g[i] = span[p + 1];
            b[i] = span[p + 2];
            luma[i] = (byte)((span[p] * 77 + span[p + 1] * 150 + span[p + 2] * 29) >> 8);
        }
        int w = bitmap.Width, h = bitmap.Height;
        return new ColorChannels(new GrayImage(w, h, luma), new GrayImage(w, h, r), new GrayImage(w, h, g), new GrayImage(w, h, b));
    }

    private static SKBitmap DecodeBitmap(byte[] data, int maxSide)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data))
            ?? throw new OmrException("Görüntü dosyası okunamadı. JPEG veya PNG formatında bir fotoğraf yükleyin.");

        var info = codec.Info;
        var scale = Math.Min(1f, maxSide / (float)Math.Max(info.Width, info.Height));

        // JPEG çözücü 1/2, 1/4, 1/8 ölçekte doğrudan çözebilir; büyük fotoğraflarda belleği ciddi azaltır.
        var scaled = codec.GetScaledDimensions(scale);
        var bitmap = new SKBitmap(new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var result = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            throw new OmrException("Görüntü çözülemedi.");
        }

        if (Math.Max(bitmap.Width, bitmap.Height) > maxSide)
        {
            var s = maxSide / (float)Math.Max(bitmap.Width, bitmap.Height);
            var resized = bitmap.Resize(
                new SKImageInfo(Math.Max(1, (int)(bitmap.Width * s)), Math.Max(1, (int)(bitmap.Height * s)), SKColorType.Rgba8888, SKAlphaType.Premul),
                new SKSamplingOptions(SKFilterMode.Linear));
            bitmap.Dispose();
            bitmap = resized;
        }
        return bitmap;
    }

    private static GrayImage FromRgba(SKBitmap bitmap)
    {
        var span = bitmap.GetPixelSpan();
        var gray = new byte[bitmap.Width * bitmap.Height];
        for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
            gray[i] = (byte)((span[p] * 77 + span[p + 1] * 150 + span[p + 2] * 29) >> 8); // ITU-R BT.601 parlaklık
        return new GrayImage(bitmap.Width, bitmap.Height, gray);
    }

    /// <summary>
    /// Uyarlamalı eşikleme (Bradley yöntemi): piksel, çevresindeki pencerenin ortalamasından belirgin koyuysa "mürekkep" sayılır.
    /// Fotoğraftaki gölge ve ışık farklarından etkilenmez; sabit eşik kullanılsaydı kâğıdın karanlık köşesi baştan dolu okunurdu.
    /// </summary>
    public bool[] AdaptiveThreshold(int window, double sensitivity = 0.15)
    {
        var w = Width;
        var h = Height;
        var integral = new long[(w + 1) * (h + 1)];
        for (var y = 0; y < h; y++)
        {
            long rowSum = 0;
            for (var x = 0; x < w; x++)
            {
                rowSum += Pixels[y * w + x];
                integral[(y + 1) * (w + 1) + x + 1] = integral[y * (w + 1) + x + 1] + rowSum;
            }
        }

        var half = window / 2;
        var dark = new bool[w * h];
        for (var y = 0; y < h; y++)
        {
            var y0 = Math.Max(0, y - half);
            var y1 = Math.Min(h - 1, y + half);
            for (var x = 0; x < w; x++)
            {
                var x0 = Math.Max(0, x - half);
                var x1 = Math.Min(w - 1, x + half);
                var count = (x1 - x0 + 1) * (y1 - y0 + 1);
                var sum = integral[(y1 + 1) * (w + 1) + x1 + 1] - integral[y0 * (w + 1) + x1 + 1]
                          - integral[(y1 + 1) * (w + 1) + x0] + integral[y0 * (w + 1) + x0];
                dark[y * w + x] = Pixels[y * w + x] * count < sum * (1 - sensitivity);
            }
        }
        return dark;
    }

    /// <summary>Çift doğrusal (bilinear) örnekleme; sınır dışında beyaz döner.</summary>
    public byte SampleBilinear(double x, double y)
    {
        if (x < 0 || y < 0 || x > Width - 1 || y > Height - 1) return 255;
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, Width - 1);
        var y1 = Math.Min(y0 + 1, Height - 1);
        var fx = x - x0;
        var fy = y - y0;
        var top = this[x0, y0] * (1 - fx) + this[x1, y0] * fx;
        var bottom = this[x0, y1] * (1 - fx) + this[x1, y1] * fx;
        return (byte)Math.Round(top * (1 - fy) + bottom * fy);
    }

    public byte[] EncodePng() => EncodePng(Width, Height, Pixels);

    public static byte[] EncodePng(int width, int height, byte[] gray)
    {
        var rgba = new byte[gray.Length * 4];
        for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
        {
            rgba[p] = rgba[p + 1] = rgba[p + 2] = gray[i];
            rgba[p + 3] = 255;
        }

        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        System.Runtime.InteropServices.Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}

public class OmrException(string message) : Exception(message);

/// <summary>Mürekkebin hangi görüntü kanalında aranacağı.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<InkChannel>))]
public enum InkChannel { Luma, Red, Green, Blue }

/// <summary>Aynı görüntünün parlaklık ve renk kanalları.</summary>
public sealed record ColorChannels(GrayImage Luma, GrayImage Red, GrayImage Green, GrayImage Blue)
{
    public int Width => Luma.Width;
    public int Height => Luma.Height;

    public GrayImage Get(InkChannel channel) => channel switch
    {
        InkChannel.Red => Red,
        InkChannel.Green => Green,
        InkChannel.Blue => Blue,
        _ => Luma
    };

    /// <summary>Bir dörtgen bölgeyi (homografiyle) düzleştirip renkli JPEG olarak kodlar.</summary>
    public byte[] WarpToJpeg(Homography h, int width, int height, int quality = 88)
    {
        var rgba = new byte[width * height * 4];
        for (var v = 0; v < height; v++)
            for (var u = 0; u < width; u++)
            {
                var (x, y) = h.Map(u + 0.5, v + 0.5);
                var p = (v * width + u) * 4;
                rgba[p] = Red.SampleBilinear(x, y);
                rgba[p + 1] = Green.SampleBilinear(x, y);
                rgba[p + 2] = Blue.SampleBilinear(x, y);
                rgba[p + 3] = 255;
            }

        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        System.Runtime.InteropServices.Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }
}

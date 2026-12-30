using OptikSinav.Omr;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>
/// Öğretmenin basılı soru kâğıdı (karekodsuz, köşe işaretsiz) ve öğrencinin onun üzerine yazdıkları. Kâğıtlar sabit tohumla
/// çizilir: aynı biçim her zaman aynı kâğıttır.
/// </summary>
internal static class CameraExam
{
    /// <param name="Mark">Şık harfinden sonraki işaret: ')' veya '.'.</param>
    /// <param name="Text">Verilirse yalnızca kelimeler değişir: aynı düzende basılmış başka bir sınav.</param>
    /// <param name="Number">Soru numarasının biçimi; uzunsa ("Soru {0}") sorunun üstündeki satıra yazılır.</param>
    /// <param name="Numbers">Soruların basılı numaraları (çizim sırasıyla: önce sol sütun); verilmezse 1, 2, 3… 0 ise numara basılmaz.</param>
    public sealed record Style(int Seed, string Font, float Size, int Columns = 1, bool Lower = false, char Mark = ')', bool Line = false, string? Title = null, int Options = 5, string? Layout = null, int? Text = null,
        string Number = "{0}.", int[]? Numbers = null);

    public sealed record Option(int Question, char Letter, RectMm Box);

    public static readonly Style Times = new(100, "Times New Roman", 3.9f, Title: "Nesne Tabanlı Programlama Vize Sınavı");
    public static readonly Style TwoColumns = new(101, "Calibri", 3.5f, Columns: 2, Line: true);
    public static readonly Style Arial = new(102, "Arial", 3.9f);
    public static readonly Style Small = new(103, "Verdana", 3.2f, Columns: 2);
    public static readonly Style LowerCase = new(104, "Cambria", 3.9f, Lower: true, Title: "Muhasebe Bölümü Final Sınavı");
    public static readonly Style Dots = new(105, "Arial", 3.7f, Mark: '.', Options: 4);

    private static readonly string[] Words =
        ("aşağıdaki programlama dilinde değişken tanımlama işlemi için hangi ifade doğru olarak verilmiştir sınıf nesne yöntem dizi döngü koşul bellek "
         + "işlemci veri tabanı sorgu tablo anahtar ağ protokol adres sunucu istemci kayıt sıralama arama ağaç yığın kuyruk karmaşıklık fonksiyon parametre "
         + "dönüş değeri kalıtım arayüz soyut derleyici Ankara Celal BIOS HTML CD ABD").Split(' ');

    /// <summary>Boş veya doldurulmuş sayfa (200 dpi) ve şıkların gerçek yerleri.</summary>
    /// <param name="answers">Soru başına işaretlenen şık ('-' boş); null ise kâğıt boştur.</param>
    /// <param name="hand">Öğrencinin el yazısını belirleyen sayı.</param>
    public static (SKBitmap Page, List<Option> Options) Draw(Style style, string? answers = null, int hand = 1)
    {
        const float scale = 200 / 25.4f;
        var page = new SKBitmap((int)(210 * scale), (int)(297 * scale));
        using var canvas = new SKCanvas(page);
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);

        var random = new Random(style.Seed);
        var text = style.Text is { } seed ? new Random(seed) : random;
        var options = new List<Option>();
        using var ink = new SKPaint { Color = new SKColor(20, 20, 20), IsAntialias = true };
        using var font = new SKFont(SKTypeface.FromFamilyName(style.Font), style.Size);
        using var bold = new SKFont(SKTypeface.FromFamilyName(style.Font, SKFontStyle.Bold), style.Size);

        float y = 20, line = style.Size * 1.45f, step = style.Size * 1.5f;
        if (style.Title is not null)
        {
            canvas.DrawText("Meslek Yüksekokulu " + style.Title, 105, y, SKTextAlign.Center, bold, ink);
            canvas.DrawText("Ad Soyad: ............................................   No: ..........................", 20, y + 9, SKTextAlign.Left, font, ink);
            y += 19;
        }
        var width = style.Columns == 2 ? 82f : 170f;
        if (style.Line) canvas.DrawRect(105.4f, y - 4, 0.25f, 280 - y, ink);

        var question = 0;
        for (var column = 0; column < style.Columns; column++)
        {
            float x = 20 + column * 90, at = y;
            while (true)
            {
                var layout = style.Layout ?? (style.Columns == 2 ? "column" : random.Next(3) switch { 0 => "row", 1 => "rows", _ => "column" });
                var lines = 1 + random.Next(2);
                var rows = layout == "column" ? style.Options : layout == "row" ? 1 : 2;
                if (at + lines * line + rows * step + 5 > 282) break;

                var number = style.Numbers?.ElementAtOrDefault(question) ?? question + 1;
                if (number > 0) canvas.DrawText(string.Format(style.Number, number), x, at, SKTextAlign.Left, bold, ink);
                if (style.Number.Length > 5) at += line;
                for (var l = 0; l < lines; l++, at += line)
                    canvas.DrawText(Sentence(l == lines - 1 ? 0.55f : 1) + (l == lines - 1 ? "?" : ""), x + 7, at, SKTextAlign.Left, font, ink);
                for (var i = 0; i < style.Options; i++)
                {
                    var (ox, oy) = layout switch
                    {
                        "column" => (x + 7, at + i * step),
                        "row" => (x + 7 + i * (width - 8) / style.Options, at),
                        _ => (x + 7 + i % 3 * (width - 8) / 3, at + i / 3 * step)
                    };
                    var letter = (char)('A' + i);
                    var label = $"{(style.Lower ? char.ToLowerInvariant(letter) : letter)}{style.Mark}";
                    var word = Words[text.Next(Words.Length)];
                    canvas.DrawText($"{label} {(layout == "row" && word.Length > 9 ? word[..8] : word)}", ox, oy, SKTextAlign.Left, font, ink);
                    font.MeasureText(label, out var r);
                    options.Add(new Option(question, letter, new RectMm(ox + r.Left, oy + r.Top, r.Width, r.Height)));
                }
                at += rows * step + 5;
                question++;
            }
        }
        if (answers is not null) Write(canvas, style, options, answers, new Random(hand));
        return (page, options);

        string Sentence(float share)
        {
            var sentence = "";
            while (font.MeasureText(sentence) < (width - 9) * share)
            {
                var word = Words[text.Next(Words.Length)];
                if (font.MeasureText(sentence + word + " ") > width - 9) break;
                sentence += word + " ";
            }
            return sentence;
        }
    }

    public static int QuestionCount(Style style)
    {
        var (page, options) = Draw(style);
        page.Dispose();
        return options.Max(o => o.Question) + 1;
    }

    /// <summary>Titrek ve kaymış yuvarlak, çarpı veya tik; ad soyad, numara ve boş yerlere karalanmış işlem notları.</summary>
    private static void Write(SKCanvas canvas, Style style, List<Option> options, string answers, Random hand)
    {
        using var pen = new SKPaint
        {
            Color = hand.Next(2) == 0 ? new SKColor(25, 35, 120) : new SKColor(70, 70, 72), IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.4f + (float)hand.NextDouble() * 0.2f, StrokeCap = SKStrokeCap.Round
        };
        float Shake(double range) => (float)((hand.NextDouble() - 0.5) * 2 * range);

        foreach (var o in options.Where(o => o.Question < answers.Length && answers[o.Question] == o.Letter))
        {
            float x = (float)(o.Box.X + o.Box.Width / 2) + Shake(0.6), y = (float)(o.Box.Y + o.Box.Height / 2) + Shake(0.6), radius = 2.6f + Shake(0.5);
            using var path = new SKPath();
            switch (hand.Next(4))
            {
                case 0 or 1:
                    for (var a = 0; a <= 26; a++)
                    {
                        var (t, r) = (a / 24.0 * 2 * Math.PI, radius * (1 + Shake(0.05)));
                        var p = new SKPoint(x + (float)(Math.Cos(t) * r * 1.1), y + (float)(Math.Sin(t) * r));
                        if (a == 0) path.MoveTo(p); else path.LineTo(p);
                    }
                    break;
                case 2:
                    path.MoveTo(x - 1.8f, y - 1.8f); path.LineTo(x + 1.8f, y + 1.8f);
                    path.MoveTo(x - 1.8f, y + 1.8f); path.LineTo(x + 1.8f, y - 1.8f);
                    break;
                default:
                    path.MoveTo(x - 1.6f, y); path.LineTo(x - 0.3f, y + 1.6f); path.LineTo(x + 2.4f, y - 2.4f);
                    break;
            }
            canvas.DrawPath(path, pen);
        }

        if (style.Title is not null)
        {
            using var font = new SKFont(SKTypeface.FromFamilyName("Segoe Script") ?? SKTypeface.Default, 4.5f);
            using var ink = new SKPaint { Color = pen.Color, IsAntialias = true };
            canvas.DrawText("Ayşe Yılmaz", 42, 28.5f, SKTextAlign.Left, font, ink);
            canvas.DrawText("2026" + hand.Next(100, 999), 112, 28.5f, SKTextAlign.Left, font, ink);
        }
        for (var i = 0; i < 6; i++)
        {
            float x = 60 + hand.Next(120), y = 45 + hand.Next(225);
            if (options.Any(o => Math.Abs(o.Box.X - x) < 15 && Math.Abs(o.Box.Y - y) < 7)) continue;
            using var path = new SKPath();
            path.MoveTo(x, y);
            for (var j = 0; j < 8; j++) path.LineTo(x + j * 1.6f, y + Shake(1.6));
            canvas.DrawPath(path, pen);
        }
    }

    /// <summary>Düz durmayan kâğıt: satırlar ve sütunlar yay biçiminde <paramref name="mm"/> kadar kayar.</summary>
    public static SKBitmap Curl(SKBitmap page, float mm)
    {
        int w = page.Width, h = page.Height;
        var (k, source, target) = (w / 210f, page.Pixels, new SKColor[w * h]);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var sy = (int)(y + mm * k * Math.Sin(Math.PI * x / w) * Math.Sin(Math.PI * y / h));
                var sx = (int)(x + 0.6 * mm * k * Math.Sin(2 * Math.PI * y / h) * Math.Sin(Math.PI * x / w));
                target[y * w + x] = sx >= 0 && sx < w && sy >= 0 && sy < h ? source[sy * w + sx] : SKColors.White;
            }
        return new SKBitmap(w, h) { Pixels = target };
    }

    /// <summary>Netliği kaçmış ve kumlu çekim.</summary>
    public static byte[] Blur(byte[] jpeg, float sigma, int noise = 6)
    {
        using var source = SKBitmap.Decode(jpeg);
        using var target = new SKBitmap(source.Width, source.Height);
        using (var canvas = new SKCanvas(target))
        using (var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma) }) canvas.DrawBitmap(source, 0, 0, paint);
        var random = new Random(4);
        var pixels = target.Pixels;
        for (var i = 0; i < pixels.Length; i++)
        {
            var n = random.Next(-noise, noise + 1);
            byte Add(byte v) => (byte)Math.Clamp(v + n, 0, 255);
            pixels[i] = new SKColor(Add(pixels[i].Red), Add(pixels[i].Green), Add(pixels[i].Blue));
        }
        target.Pixels = pixels;
        using var image = SKImage.FromBitmap(target);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }

    /// <summary>Rastgele cevaplar (yaklaşık onda biri boş).</summary>
    public static string RandomAnswers(int questions, int options, int seed)
    {
        var random = new Random(seed);
        return string.Concat(Enumerable.Range(0, questions).Select(_ => random.Next(12) == 0 ? '-' : (char)('A' + random.Next(options))));
    }
}

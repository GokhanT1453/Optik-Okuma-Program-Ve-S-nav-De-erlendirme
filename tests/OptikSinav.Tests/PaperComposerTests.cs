using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using OptikSinav.Omr;
using OptikSinav.BLL.WordPapers;
using SkiaSharp;
using UglyToad.PdfPig;

namespace OptikSinav.Tests;

/// <summary>Soruların kâğıda yerleştirilmesi, PDF ve Word dosyaları. Basılan sayfanın üst kısmı okuyucuyla okunur.</summary>
public class PaperComposerTests
{
    private const string PictureFile = "0123456789abcdef0123456789abcdef.png";

    /// <summary>Resimli, tablolu, uzun ve kısa şıklı, üst simgeli sorulardan oluşan kâğıt.</summary>
    internal static ParsedPaper Paper(int count)
    {
        var blocks = new List<PaperBlock>();
        void Line(params PaperRun[] runs) => blocks.Add(new PaperBlock { Runs = [.. runs] });
        PaperRun T(string text) => new() { Text = text };
        for (var i = 1; i <= count; i++)
            switch (i % 5)
            {
                case 1:
                    Line(T($"{i}. Aşağıdakilerden hangisi "), new PaperRun { Text = "yanlıştır", Bold = true, Underline = true }, T("? (∑, α ≤ β ⇒ γ)"));
                    Line(T("A) kısa B) orta C) uzun D) çok E) az"));
                    break;
                case 2:
                    Line(T($"{i}. Şekildeki alan kaç cm"), new PaperRun { Text = "2", Script = "sup" }, T(" olur? H"), new PaperRun { Text = "2", Script = "sub" }, T("O"));
                    Line(new PaperRun { Text = "\uFFFC", Image = PictureFile, W = 60, H = 25 });
                    Line(T("A) 12 B) 24"));
                    break;
                case 3:
                    Line(T($"{i}. Tabloya göre en çok satış hangi aydadır?"));
                    blocks.Add(new PaperBlock { Rows = [.. new[] { ("Ay", "Satış"), ("Ocak", "120"), ("Şubat", "340") }.Select(r => new List<List<PaperBlock>>
                        { new() { new PaperBlock { Runs = [T(r.Item1)] } }, new() { new PaperBlock { Runs = [T(r.Item2)] } } })] });
                    Line(T("A) Ocak"));
                    Line(T("B) Şubat"));
                    Line(T("C) İkisi de aynı"));
                    break;
                case 4:
                    Line(T($"{i}. Nesne yönelimli programlamada bir sınıfın başka bir sınıfın özelliklerini ve metotlarını devralmasına ne ad verilir; bu özellik hangi amaçla kullanılır?"));
                    Line(T("A) Kapsülleme; verinin dışarıdan değiştirilmesini önlemek için"));
                    Line(T("B) Kalıtım; ortak davranışları tek yerde yazıp yeniden kullanmak için"));
                    Line(T("C) Çok biçimlilik; aynı metodu farklı biçimlerde çalıştırmak için"));
                    Line(T("D) Soyutlama; gereksiz ayrıntıları gizlemek için"));
                    break;
                default:
                    Line(T($"{i}. int türünde 10 / 4 kaçtır?"));
                    Line(T("A) 2 B) 2,5 C) 3 D) 4 E) 0"));
                    break;
            }
        return QuestionParser.Parse(blocks);
    }

    internal static byte[] Picture()
    {
        using var bitmap = new SKBitmap(480, 200);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.LightSteelBlue);
        using var pen = new SKPaint { Color = SKColors.DarkRed, StrokeWidth = 8, Style = SKPaintStyle.Stroke };
        canvas.DrawOval(240, 100, 180, 70, pen);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static readonly byte[] PictureBytes = Picture();
    private static byte[]? Load(string file) => file == PictureFile ? PictureBytes : null;

    internal static QuestionSheetHeader Header(ParsedPaper paper) =>
        new("Deneme Üniversitesi, Bilgisayar Programcılığı Bölümü", "Programlama Dersi Vize Sınavı", 42, paper.Revision);

    /// <summary>Gözle bakmak için: OPTIK_KAGIT klasörü verildiyse dosyalar oraya yazılır.</summary>
    private static void Keep(string name, byte[] content)
    {
        if (Environment.GetEnvironmentVariable("OPTIK_KAGIT") is { Length: > 0 } dir) File.WriteAllBytes(Path.Combine(dir, name), content);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(20, 2)]
    [InlineData(20, 1)]
    [InlineData(37, 2)]
    [InlineData(60, 2)]
    public void Composed_first_page_is_read_and_answers_are_not_printed(int count, int columns)
    {
        var paper = Paper(count);
        Assert.Equal(count, paper.Questions.Count);
        Assert.Empty(paper.Notes);
        using var composer = new PaperComposer(paper, Header(paper), columns, Load);
        var random = new Random(count);
        var answers = string.Concat(paper.Questions.Select(q => random.Next(7) == 0 ? '-' : (char)('A' + random.Next(q.Options.Count))));

        using var sheet = composer.Bitmap(1, 200, new QuestionSheetFill(answers, "2024101057", "Elif Yılmaz", "A"));
        var read = QuestionSheetReader.Read(PhotoSim.Photograph(sheet, rotateDegrees: 2.5f, shadow: true, scale: 1.05f), count, 5, [.. paper.Questions.Select(q => q.Options.Count)]);
        Assert.Equal((answers, "2024101057", paper.Revision), (read.Answers, read.StudentNumber, read.Qr!.Revision));

        // PDF: bütün sorular sırayla, doğru cevaba dair hiçbir şey yok
        var pdf = composer.Pdf();
        Keep($"kagit-{count}-{columns}.pdf", pdf);
        for (var p = 1; p <= composer.PageCount; p++) Keep($"kagit-{count}-{columns}-{p}.png", composer.Png(p, 110, p == 1 ? new QuestionSheetFill(answers, "2024101057", "Elif Yılmaz", "A") : null));
        using var document = PdfDocument.Open(pdf);
        Assert.Equal(composer.PageCount, document.NumberOfPages);
        var text = string.Concat(document.GetPages().Select(p => string.Concat(p.Letters.Select(l => l.Value))).SelectMany(t => t).Where(c => !char.IsWhiteSpace(c)));
        Assert.Contains("Aşağıdakilerdenhangisiyanlıştır", text);
        Assert.DoesNotContain("evap anahtar", text);
    }

    [Fact]
    public void Questions_stay_inside_the_page_and_whole()
    {
        var paper = Paper(40);
        using var composer = new PaperComposer(paper, Header(paper), 2, Load);
        Assert.InRange(composer.PageCount, 2, 6);
        for (var page = 1; page <= composer.PageCount; page++)
        {
            using var bitmap = composer.Bitmap(page, 100);
            using var blank = page == 1 ? QuestionSheetRenderer.RenderBitmap(Header(paper), [.. paper.Questions.Select(q => q.Options.Count)], dpi: 100) : null;
            var scale = 100 / 25.4;
            for (var y = 0; y < bitmap.Height; y++)
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var (mx, my) = (x / scale, y / scale);
                    var margin = mx < 12.5 || mx > 197.5 || my > 282.8 || page > 1 && my < 13.5 || mx is > 101.7 and < 108.3 && page > 1; // kenarlar ve iki sütunun arası
                    if (margin && bitmap.GetPixel(x, y).Red < 200 && (blank is null || blank.GetPixel(x, y).Red >= 200)) Assert.Fail($"{page}. sayfada kenara taşan yazı: {mx:0}, {my:0} mm");
                }
        }
    }

    [Fact]
    public void Question_longer_than_a_page_is_split_and_wide_content_is_shrunk()
    {
        var word = new string('w', 400);
        var paper = QuestionParser.Parse([
            new PaperBlock { Runs = [new PaperRun { Text = "1. " + word + " " + string.Join(' ', Enumerable.Repeat("uzun bir paragraf cümlesi", 900)) }] },
            new PaperBlock { Runs = [new PaperRun { Text = "A) x B) y" }] },
            new PaperBlock { Runs = [new PaperRun { Text = "2. Büyük resim" }] },
            new PaperBlock { Runs = [new PaperRun { Text = "\uFFFC", Image = PictureFile, W = 400, H = 390 }] },
            new PaperBlock { Runs = [new PaperRun { Text = "A) x B) y" }] }]);
        Assert.Equal(2, paper.Questions.Count);
        foreach (var columns in new[] { 1, 2 })
        {
            using var composer = new PaperComposer(paper, Header(paper), columns, Load);
            Assert.InRange(composer.PageCount, 2, 12);
            Assert.NotEmpty(composer.Pdf());
        }
    }

    [Theory]
    [InlineData(20, 2)]
    [InlineData(37, 1)]
    public void Word_file_is_valid_editable_and_has_the_optic_part_as_one_picture(int count, int columns)
    {
        var paper = Paper(count);
        using var composer = new PaperComposer(paper, Header(paper), columns, Load);
        var docx = WordExporter.Build(paper, Header(paper), composer, Load);
        Keep($"kagit-{count}-{columns}.docx", docx);

        using var document = WordprocessingDocument.Open(new MemoryStream(docx), false);
        var errors = new OpenXmlValidator().Validate(document).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Take(5).Select(e => $"{e.Path?.XPath}: {e.Description}")));

        var main = document.MainDocumentPart!;
        var text = main.Document!.Body!.InnerText;
        Assert.Contains("1. Aşağıdakilerden hangisi yanlıştır?", text);
        Assert.Contains($"{count}. ", text);
        Assert.DoesNotContain("evap anahtar", text, StringComparison.OrdinalIgnoreCase);
        var header = Assert.Single(main.HeaderParts);
        var picture = Assert.Single(header.ImageParts);
        Assert.Single(main.ImageParts); // aynı resim bir kez saklanır

        // Üst bilgideki resim tek başına da okunur
        using var stream = picture.GetStream();
        using var copy = new MemoryStream();
        stream.CopyTo(copy); // sıkıştırılmış akış parça parça okunur; Skia yarım resim çözer
        using var bitmap = SKBitmap.Decode(copy.ToArray());
        Assert.Equal((2480, 3508), (bitmap.Width, bitmap.Height));
        using var smaller = bitmap.Resize(new SKImageInfo(1654, 2339), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        Assert.Equal(new string('-', count), QuestionSheetReader.Read(PhotoSim.Photograph(smaller, scale: 1.05f), count, 5, [.. paper.Questions.Select(q => q.Options.Count)]).Answers);
    }

    /// <summary>
    /// Word'ün kendi bastığı sayfa: OPTIK_WORD_SAYFA, kagit-20-2.docx'in Word'de PDF'e çevrilip görüntüye dönüştürülmüş ilk sayfasıdır.
    /// Verilmediyse sınanmaz.
    /// </summary>
    [Fact]
    public void Page_printed_by_word_is_read()
    {
        if (Environment.GetEnvironmentVariable("OPTIK_WORD_SAYFA") is not { Length: > 0 } file) return;
        var paper = Paper(20);
        using var page = SKBitmap.Decode(file);
        using (var canvas = new SKCanvas(page))
        using (var pencil = new SKPaint { Color = new SKColor(50, 50, 50), IsAntialias = true })
        {
            canvas.Scale(page.Width / 210f);
            var layout = new QuestionSheetLayout(20);
            for (var q = 0; q < 20; q++) { var c = layout.AnswerBubble(q, q % paper.Questions[q].Options.Count); canvas.DrawCircle((float)c.X, (float)c.Y, 1.9f, pencil); }
        }
        var read = QuestionSheetReader.Read(PhotoSim.Photograph(page, rotateDegrees: 2, scale: 1.05f), 20, 5, [.. paper.Questions.Select(q => q.Options.Count)]);
        Assert.Equal(string.Concat(paper.Questions.Select((q, i) => (char)('A' + i % q.Options.Count))), read.Answers);
        Assert.Equal(paper.Revision, read.Qr!.Revision);
    }
}

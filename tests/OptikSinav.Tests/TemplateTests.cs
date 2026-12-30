using OptikSinav.Omr;
using OptikSinav.Omr.Templates;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>
/// Kayıtlı optik şablonları: başka bir kurumun formunun boş örneği okutulur, alanlar tanımlanır, doldurulmuş formlar
/// bu şablona göre okunur.
/// </summary>
public class TemplateTests
{
    private const string PinkAnswers = "ABCDEEDCBAABCDE-BCDEAEDCB" + "CCCCCDDDDDAEBEC-ABBADEECA"; // 2 × 25
    private const string BlackAnswers = "ABCDDCBAABCD-ABDCBADCBACDABDC";

    private static byte[] Jpeg(SKBitmap bmp)
    {
        using var img = SKImage.FromBitmap(bmp);
        return img.Encode(SKEncodedImageFormat.Jpeg, 90).ToArray();
    }

    private static (OmrTemplate Template, byte[] Image) Build(ForeignForms.Kind kind, byte[] blankPhoto)
    {
        var blank = TemplateBuilder.CreateFromBlank(blankPhoto);
        ForeignForms.DefineRegions(blank.Template, kind);
        TemplateBuilder.Prepare(blank.Template, blank.CanonicalJpeg);
        // JSON gidiş-dönüş: veritabanında böyle saklanır
        return (OmrTemplate.FromJson(blank.Template.ToJson()), blank.CanonicalJpeg);
    }

    private static readonly Lazy<(OmrTemplate, byte[])> PinkTemplate = new(() =>
    {
        using var blank = ForeignForms.Render(ForeignForms.Kind.Pink);
        return Build(ForeignForms.Kind.Pink, PhotoSim.Photograph(blank, rotateDegrees: 2, scale: 0.92f));
    });

    private static readonly Lazy<(OmrTemplate, byte[])> BlackTemplate = new(() =>
    {
        using var blank = ForeignForms.Render(ForeignForms.Kind.Black);
        return Build(ForeignForms.Kind.Black, PhotoSim.Photograph(blank, rotateDegrees: -2, scale: 0.95f));
    });

    [Fact]
    public void Pink_form_template_uses_paper_corners_and_red_channel()
    {
        var (t, _) = PinkTemplate.Value;

        Assert.Equal(AnchorMode.PaperCorners, t.Anchor);
        Assert.Equal(InkChannel.Red, t.Ink);          // pembe baskı kırmızı kanalda kaybolur
        Assert.Equal(50, t.QuestionCount);
        Assert.Equal(5, t.OptionCount);
        Assert.True(t.IsUsable);
        Assert.Equal(1414, t.Height);                 // A4 oranına yuvarlandı
    }

    [Fact]
    public void Pink_form_is_read_from_tilted_photo()
    {
        var (t, _) = PinkTemplate.Value;
        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, PinkAnswers, "20260417");

        var result = TemplateReader.Read(t, PhotoSim.Photograph(filled, rotateDegrees: -6, perspective: 0.00008f, scale: 0.9f));

        Assert.Equal(PinkAnswers, result.Answers);
        Assert.Equal("20260417", result.StudentNumber);
        Assert.NotNull(result.NameImagePng);
    }

    [Fact]
    public void Pink_form_is_read_when_photographed_upside_down()
    {
        var (t, _) = PinkTemplate.Value;
        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, PinkAnswers, "12345678");

        var result = TemplateReader.Read(t, PhotoSim.Photograph(filled, rotateDegrees: 3, quarterTurns: 2, scale: 0.9f));

        Assert.Equal(PinkAnswers, result.Answers);
        Assert.Equal("12345678", result.StudentNumber);
    }

    [Theory]
    [InlineData(ForeignForms.Kind.Pink, 1)]
    [InlineData(ForeignForms.Kind.Black, 3)]
    public void Sideways_photo_is_read(ForeignForms.Kind kind, int quarterTurns)
    {
        var (t, _) = kind == ForeignForms.Kind.Pink ? PinkTemplate.Value : BlackTemplate.Value;
        var answers = kind == ForeignForms.Kind.Pink ? PinkAnswers : BlackAnswers + "-";
        var number = kind == ForeignForms.Kind.Pink ? "31415926" : "271828";
        using var filled = ForeignForms.Render(kind, answers, number);

        var result = TemplateReader.Read(t, PhotoSim.Photograph(filled, rotateDegrees: -3, quarterTurns: quarterTurns, scale: 0.9f));

        Assert.Equal(answers, result.Answers);
        Assert.Equal(number, result.StudentNumber);
    }

    [Fact]
    public void Black_form_template_uses_corner_marks_and_subtracts_printed_letters()
    {
        var (t, _) = BlackTemplate.Value;

        Assert.Equal(AnchorMode.CornerMarks, t.Anchor);
        Assert.Equal(InkChannel.Luma, t.Ink);
        Assert.Equal(30, t.QuestionCount);
        Assert.Equal(4, t.OptionCount);
        // Kutucukların içinde basılı harf var: boş formdaki doluluk sıfır değil, okumada çıkarılır
        Assert.True(t.BubbleRegions.SelectMany(r => r.Bubbles).Average(b => b.BlankFill) > 0.02);
    }

    [Fact]
    public void Black_form_with_vertical_options_and_horizontal_number_is_read()
    {
        var (t, _) = BlackTemplate.Value;
        using var filled = ForeignForms.Render(ForeignForms.Kind.Black, BlackAnswers, "904512");

        var result = TemplateReader.Read(t, PhotoSim.Photograph(filled, rotateDegrees: 5, perspective: 0.00006f, shadow: true, scale: 0.92f));

        Assert.Equal(BlackAnswers + "-", result.Answers); // 30. soru boş
        Assert.Equal("904512", result.StudentNumber);
    }

    [Fact]
    public void Template_from_scanner_image_reads_phone_photos()
    {
        // Tarayıcı görüntüsü: kâğıt görüntünün tamamını kaplar (zemin yok)
        using var scan = ForeignForms.Render(ForeignForms.Kind.Pink);
        var (t, _) = Build(ForeignForms.Kind.Pink, Jpeg(scan));
        Assert.Equal(AnchorMode.PaperCorners, t.Anchor);

        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, PinkAnswers, "55500011");
        var result = TemplateReader.Read(t, PhotoSim.Photograph(filled, rotateDegrees: 4, scale: 0.9f));

        Assert.Equal(PinkAnswers, result.Answers);
        Assert.Equal("55500011", result.StudentNumber);
    }

    [Theory]
    [InlineData(1.0, 0.0, 0.0)]    // soru numaraları da alanın içinde
    [InlineData(0.9, -0.5, 0.0)]   // ayrıca son şıkkın ortasından kesilmiş
    [InlineData(-0.3, 0.8, 0.9)]   // ilk şık biraz dışarıda, sağda ve üstte (başlık satırı) fazlalık
    public void Sloppily_drawn_region_still_snaps_to_printed_bubbles(double left, double right, double top)
    {
        // Kullanıcı alanı fareyle çizer: paylar hücre genişliği/yüksekliği cinsinden fazlalık (eksi = eksik).
        using var blank = ForeignForms.Render(ForeignForms.Kind.Pink);
        var made = TemplateBuilder.CreateFromBlank(Jpeg(blank)); // tarama: şablon koordinatı = mm × ölçek
        var t = made.Template;
        ForeignForms.DefineRegions(t, ForeignForms.Kind.Pink, sloppyMm: 0);
        t.Regions.RemoveAll(r => r.Type != RegionType.Answers);
        foreach (var r in t.Regions)
        {
            double cw = r.CellW, ch = r.CellH;
            r.X -= left * cw; r.W += (left + right) * cw;
            r.Y -= top * ch; r.H += top * ch;
        }

        TemplateBuilder.Prepare(t, made.CanonicalJpeg);

        double sx = t.Width / 210.0, sy = t.Height / 297.0;
        foreach (var r in t.Regions)
        {
            Assert.True(r.FitQuality > 0.95, $"oturma {r.FitQuality:0.00}");
            foreach (var b in r.Bubbles)
            {
                var (x, y) = ForeignForms.AnswerCenter(ForeignForms.Kind.Pink, b.Item, b.Choice);
                Assert.InRange(b.X, x * sx - 3, x * sx + 3);
                Assert.InRange(b.Y, y * sy - 3, y * sy + 3);
            }
        }
    }

    [Fact]
    public void Region_with_wrong_row_count_is_reported_as_loose()
    {
        using var blank = ForeignForms.Render(ForeignForms.Kind.Pink);
        var made = TemplateBuilder.CreateFromBlank(Jpeg(blank));
        ForeignForms.DefineRegions(made.Template, ForeignForms.Kind.Pink);
        made.Template.Regions[0].Rows = 17; // formda 25 satır var

        TemplateBuilder.Prepare(made.Template, made.CanonicalJpeg);

        Assert.True(made.Template.Regions[0].FitQuality < 0.8);
        Assert.True(made.Template.Regions[1].FitQuality > 0.95);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)] // ters çekilmiş
    public void Photo_with_paper_edges_outside_the_frame_is_aligned_by_print(int quarterTurns)
    {
        var (t, image) = PinkTemplate.Value;
        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, PinkAnswers, "20260417");
        var photo = PhotoSim.Photograph(filled, rotateDegrees: 1.5f, scale: 1.42f, quarterTurns: quarterTurns);

        // Kâğıdın kenarı fotoğrafta yok: yalnızca köşelere bakarak okunamaz.
        Assert.Throws<OmrException>(() => TemplateReader.Read(t, photo));

        var result = TemplateReader.Read(t, photo, image);
        Assert.Equal(PinkAnswers, result.Answers);
        Assert.Equal("20260417", result.StudentNumber);
    }

    [Fact]
    public void Form_reprinted_smaller_on_another_sheet_is_aligned_by_print()
    {
        // Formun fotoğrafı A4'e yazdırılmış: form küçülmüş, çevresinde koyu şeritler var; kâğıt kenarı formun kenarı değil.
        var (t, image) = PinkTemplate.Value;
        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, PinkAnswers, "20260417", dpi: 220);
        using var sheet = new SKBitmap(1819, 2572);
        using (var canvas = new SKCanvas(sheet))
        using (var band = new SKPaint { Color = new SKColor(60, 55, 70) })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(0, 120, sheet.Width, 2300, band);
            using var form = SKImage.FromBitmap(filled);
            canvas.DrawImage(form, SKRect.Create(150, 190, 1500, 2121), new SKSamplingOptions(SKFilterMode.Linear));
        }

        var result = TemplateReader.Read(t, PhotoSim.Photograph(sheet, rotateDegrees: -2, scale: 1.05f), image);

        Assert.Equal(PinkAnswers, result.Answers);
        Assert.Equal("20260417", result.StudentNumber);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, -1)]
    [InlineData(1, 0)]
    [InlineData(-1, 0)]
    public void Grid_shifted_by_a_whole_row_or_column_is_detected(int rows, int cols)
    {
        // Bir sıra kaymış ızgara da yuvarlaklara "oturur"; fark edilmezse bütün cevaplar sessizce yanlış okunur.
        var (t, _) = PinkTemplate.Value;
        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, PinkAnswers, "20260417");
        var luma = GrayImage.DecodeChannels(PhotoSim.Photograph(filled, rotateDegrees: 1.5f, scale: 0.92f)).Luma;
        var (h, _) = TemplateReader.FindPose(t, luma, null);
        var r = t.Regions.First(x => x.Type == RegionType.Answers);
        double dx = cols * (r.Bubbles[1].X - r.Bubbles[0].X), dy = rows * (r.Bubbles[r.Columns].Y - r.Bubbles[0].Y);

        Assert.False(TemplateReader.IsShiftedByOne(r, luma, (x, y) => h.Map(x, y)));
        Assert.True(TemplateReader.IsShiftedByOne(r, luma, (x, y) => h.Map(x + dx, y + dy)));
    }

    [Fact]
    public void Faint_printout_with_hidden_edges_is_still_read()
    {
        // Rengi solmuş, düşük karşıtlıklı çıktı: yuvarlak çerçeveleri zor seçilir ama form baskısından tanınır.
        // Soluk olan baskıdır; öğrencinin kalemi değil.
        var (t, image) = PinkTemplate.Value;
        using var filled = ForeignForms.Render(ForeignForms.Kind.Pink, PinkAnswers, "20260417", dpi: 220);
        using var faint = new SKBitmap(filled.Width, filled.Height);
        faint.Pixels = filled.Pixels.Select(p => p.Red < 120 ? p : new SKColor(Fade(p.Red), Fade(p.Green), Fade(p.Blue))).ToArray();
        static byte Fade(byte v) => (byte)(235 - (255 - v) * 0.4);
        var result = TemplateReader.Read(t, PhotoSim.Photograph(faint, rotateDegrees: 1, scale: 1.4f), image);

        Assert.Equal(PinkAnswers, result.Answers);
        Assert.Equal("20260417", result.StudentNumber);
    }

    [Fact]
    public void Wrong_template_is_rejected_even_with_template_image()
    {
        var (pink, image) = PinkTemplate.Value;
        using var black = ForeignForms.Render(ForeignForms.Kind.Black, BlackAnswers, "904512");

        Assert.Throws<OmrException>(() => TemplateReader.Read(pink, PhotoSim.Photograph(black, scale: 0.92f), image));
    }

    [Fact]
    public void Wrong_template_is_rejected()
    {
        var (pink, _) = PinkTemplate.Value;
        using var black = ForeignForms.Render(ForeignForms.Kind.Black, BlackAnswers, "904512");

        Assert.Throws<OmrException>(() => TemplateReader.Read(pink, PhotoSim.Photograph(black, scale: 0.92f)));
    }

    [Fact]
    public void Rotating_template_swaps_dimensions_and_keeps_anchor_order()
    {
        var (t, img) = PinkTemplate.Value;
        var rotated = TemplateBuilder.Rotate(t, img);

        Assert.Equal(t.Height, rotated.Template.Width);
        Assert.Equal(t.Width, rotated.Template.Height);
        Assert.Empty(rotated.Template.Regions);
        Assert.Equal(new PointMm(0, 0), rotated.Template.Anchors[0]);
        using var bmp = SKBitmap.Decode(rotated.CanonicalJpeg);
        Assert.Equal(t.Height, bmp.Width);
    }
}

using OptikSinav.Omr;
using OptikSinav.BLL.Freeform;
using UglyToad.PdfPig;

namespace OptikSinav.Tests;

/// <summary>
/// Serbest sınav kâğıdı (senaryo 2) uçtan uca: PDF → soru haritası → çerçeve basımı → boş kâğıt referansı →
/// öğrencinin kendi kâğıdında yuvarlak/çarpı ile işaretlediği şıkların fotoğraftan okunması.
/// </summary>
public class FreeformTests
{
    private const int ExamId = 7;

    private static readonly Lazy<FreeformMap> Map = new(() => QuestionMapExtractor.Extract(FreeformTestExam.CreatePdf(), 5));

    private static (FreeformPageScan Scan, bool[] Baseline) Blank(int page) =>
        BlankPages.Value[page - 1];

    private static readonly Lazy<List<(FreeformPageScan, bool[])>> BlankPages = new(() =>
        Enumerable.Range(1, FreeformTestExam.PageCount).Select(p =>
        {
            using var sheet = FreeformTestExam.RenderSheet(p, new SheetQr(SheetQr.FreeformPage, ExamId, 0, p, 2),
                new FrameIdentity(null, "ÖĞRETMEN KOPYASI"), []);
            var scan = FreeformReader.ScanPage(PhotoSim.Photograph(sheet, rotateDegrees: 3, scale: 1.0f));
            return (scan, FreeformReader.DecodeBaseline(FreeformReader.BuildBaseline(scan)));
        }).ToList());

    /// <summary>Öğrenci kâğıdının sayfalarını işaretleyip "fotoğraflar" ve okur.</summary>
    private static FreeformReadResult ReadStudent(int copyNo, Dictionary<int, (char Letter, string Mark)[]> marks,
        float rotate = -5, float perspective = 0.0001f, bool shadow = true)
    {
        var boxes = Map.Value.ToOptionBoxes();
        var toDraw = marks.SelectMany(kv => kv.Value.Select(m =>
            (boxes.Single(b => b.QuestionIndex == kv.Key && b.Letter == m.Letter), m.Mark))).ToList();

        var pages = Enumerable.Range(1, FreeformTestExam.PageCount).Select(p =>
        {
            using var sheet = FreeformTestExam.RenderSheet(p, new SheetQr(SheetQr.FreeformPage, ExamId, copyNo, p, 2),
                new FrameIdentity("2026001", "AYŞE YILMAZ"), toDraw);
            var scan = FreeformReader.ScanPage(PhotoSim.Photograph(sheet, rotate, perspective, shadow, scale: 0.95f));
            return (scan, Blank(p).Baseline);
        }).ToList();

        return FreeformReader.ReadAnswers(pages, boxes, Map.Value.QuestionCount);
    }

    [Fact]
    public void Question_map_is_extracted_from_pdf_text()
    {
        var map = Map.Value;

        Assert.True(map.IsValid, string.Join(" | ", map.Errors));
        Assert.Equal(2, map.PageCount);
        Assert.Equal([1, 2, 3, 4, 5, 6], map.Questions.Select(q => q.Number));
        Assert.All(map.Questions, q => Assert.Equal("ABCDE", new string(q.Options.Select(o => o.Letter).ToArray())));
        Assert.Equal([1, 1, 1, 1, 2, 2], map.Questions.Select(q => q.Options[0].Page));

        // Tek satırdaki şıklar soldan sağa, alt alta olanlar yukarıdan aşağı
        var row = map.Questions[1].Options;
        Assert.True(row.Zip(row.Skip(1)).All(p => p.Second.X > p.First.X + 20));
        var col = map.Questions[0].Options;
        Assert.True(col.Zip(col.Skip(1)).All(p => p.Second.Y > p.First.Y + 5));
        Assert.Empty(map.Warnings);
    }

    [Fact]
    public void Stamped_pdf_contains_copies_and_keeps_original_text()
    {
        var stamped = PdfStamper.Stamp(FreeformTestExam.CreatePdf(), ExamId,
            [new StampCopy(PdfStamper.TeacherCopy, null), new StampCopy(1, new FrameIdentity("2026001", "AYŞE YILMAZ")), new StampCopy(2, null)]);

        using var doc = PdfDocument.Open(stamped);
        Assert.Equal(6, doc.NumberOfPages); // 3 kopya × 2 sayfa
        Assert.Contains("Ankara", doc.GetPage(3).Text);
        Assert.Equal(18, QuestionMapExtractor.Extract(stamped, 5).Questions.Count); // her kopyada 6 soru
    }

    [Fact]
    public void Blank_page_scan_reads_qr()
    {
        var (scan, _) = Blank(2);
        Assert.Equal(new SheetQr(SheetQr.FreeformPage, ExamId, 0, 2, 2), scan.Qr);
    }

    [Fact]
    public void Circled_and_crossed_options_are_read_across_pages()
    {
        var result = ReadStudent(1, new()
        {
            [0] = [('B', "circle")],
            [1] = [('B', "circle")],
            [2] = [('C', "cross")],
            [3] = [('C', "circle")],
            [4] = [('B', "cross")],
            [5] = [('C', "circle")],
        });

        Assert.Equal("BBCCBC", result.Answers);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Blank_and_multiple_marks_are_flagged()
    {
        var result = ReadStudent(2, new()
        {
            [0] = [('A', "circle")],
            [1] = [('A', "circle"), ('D', "circle")], // iki şık
            [3] = [('E', "circle")],
            // 2 ve 4, 5 boş bırakıldı (index 2, 4, 5)
        }, rotate: 6, shadow: false);

        Assert.Equal("A*-E--", result.Answers);
        Assert.Contains(result.Warnings, w => w.Contains("birden fazla"));
    }

    [Fact]
    public void Upside_down_page_is_read()
    {
        var boxes = Map.Value.ToOptionBoxes();
        var marks = new[] { (boxes.Single(b => b.QuestionIndex == 4 && b.Letter == 'D'), "circle") };
        using var sheet = FreeformTestExam.RenderSheet(2, new SheetQr(SheetQr.FreeformPage, ExamId, 3, 2, 2), null, marks);
        var scan = FreeformReader.ScanPage(PhotoSim.Photograph(sheet, quarterTurns: 2, scale: 1.0f));

        Assert.Equal(2, scan.Qr.Page);
        var page2Questions = boxes.Where(b => b.Page == 2).ToList();
        var result = FreeformReader.ReadAnswers([(scan, Blank(2).Baseline)], page2Questions, Map.Value.QuestionCount);
        Assert.Equal('D', result.Answers[4]);
    }

    [Fact]
    public void Missing_page_is_reported()
    {
        using var sheet = FreeformTestExam.RenderSheet(1, new SheetQr(SheetQr.FreeformPage, ExamId, 1, 1, 2), null, []);
        var scan = FreeformReader.ScanPage(PhotoSim.Photograph(sheet, scale: 1.0f));

        var ex = Assert.Throws<OmrException>(() =>
            FreeformReader.ReadAnswers([(scan, Blank(1).Baseline)], Map.Value.ToOptionBoxes(), Map.Value.QuestionCount));
        Assert.Contains("2. sayfa", ex.Message);
    }

    [Fact]
    public void Number_write_area_does_not_include_copy_page_caption()
    {
        // Listesiz basım: üstte "Ad Soyad ___ No ___" satırı ve sağ üstte "Kopya 5 · Sayfa 1/2" yazısı.
        // Numara kırpıntısında yalnızca boş yazı alanı (ve alt çizgi) olmalı; kopya/sayfa rakamları OCR'a karışmamalı.
        using var sheet = FreeformTestExam.RenderSheet(1, new SheetQr(SheetQr.FreeformPage, ExamId, 5, 1, 2), null, []);
        var scan = FreeformReader.ScanPage(PhotoSim.Photograph(sheet, rotateDegrees: 2, scale: 1.0f));

        using var crop = SkiaSharp.SKBitmap.Decode(scan.NumberImagePng);
        var dark = 0;
        for (var y = 0; y < crop.Height * 0.6; y++)      // alt çizginin üstü
            for (var x = 0; x < crop.Width; x++)
                if (crop.GetPixel(x, y).Red < 110) dark++;
        Assert.True(dark < crop.Width * crop.Height * 0.005, $"yazı alanında {dark} koyu piksel");
    }

    [Fact]
    public void Optical_form_photo_is_rejected_as_freeform()
    {
        var photo = OmrEngineTests.Photo(new FormFill("ABC"));
        Assert.Throws<OmrException>(() => FreeformReader.ScanPage(photo));
    }
}

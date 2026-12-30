using OptikSinav.Omr;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>
/// OMR motoru testleri. Form, FormRenderer ile doldurulmuş halde çizilir; ardından masa zemini, eğiklik, perspektif,
/// gölge ve döndürme eklenerek telefonla çekilmiş bir fotoğraf taklit edilir ve JPEG olarak sıkıştırılır.
/// </summary>
public class OmrEngineTests
{
    private const string Answers40 = "BDACE ABDCE CABED DEBAC ABCDE EDCBA BADCE -CEAB";
    private static string Clean(string s) => s.Replace(" ", "");

    internal static byte[] Photo(FormFill fill, int optionCount = 5, float rotateDegrees = 0, float perspective = 0,
        bool shadow = false, int quarterTurns = 0, int quality = 85, float scale = 1.15f, int? examId = null, int bookletCount = 1)
    {
        using var form = FormRenderer.RenderBitmap(new FormHeader("BIL101 - Programlamaya Giriş", "1. Ara Sınav", examId, bookletCount), optionCount, fill, dpi: 150);
        return PhotoSim.Photograph(form, rotateDegrees, perspective, shadow, quarterTurns, quality, scale);
    }

    [Fact]
    public void Reads_straight_photo_exactly()
    {
        var result = OmrEngine.Read(Photo(new FormFill(Clean(Answers40), "2026014", "AYŞE YILMAZ")));

        Assert.Equal(Clean(Answers40), result.AnswersFor(40));
        Assert.Equal("2026014", result.StudentNumber);
        Assert.Equal(40, result.AnsweredQuestionCount);
        Assert.Empty(result.Warnings);
        Assert.True(result.Confidence > 0.3, $"confidence {result.Confidence}");
    }

    [Fact]
    public void Reads_tilted_photo_with_perspective_and_shadow()
    {
        var result = OmrEngine.Read(Photo(new FormFill(Clean(Answers40), "2026014"),
            rotateDegrees: 8, perspective: 0.00012f, shadow: true, quality: 70, scale: 0.9f));

        Assert.Equal(Clean(Answers40), result.AnswersFor(40));
        Assert.Equal("2026014", result.StudentNumber);
    }

    [Fact]
    public void Photo_with_corner_outside_frame_is_rejected_instead_of_guessed()
    {
        // Üst köşe işaretleri kadraj dışında kalır: motor yanlış okuma üretmek yerine yeniden çekim istemeli.
        var photo = Photo(new FormFill(Clean(Answers40), "2026014"), rotateDegrees: 8, perspective: 0.00012f, scale: 1.15f);

        var ex = Assert.Throws<OmrException>(() => OmrEngine.Read(photo));
        Assert.Contains("yeniden çekin", ex.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Detects_orientation_when_sheet_is_rotated(int quarterTurns)
    {
        var result = OmrEngine.Read(Photo(new FormFill(Clean(Answers40), "2026014"), rotateDegrees: -4, quarterTurns: quarterTurns));

        Assert.Equal(Clean(Answers40), result.AnswersFor(40));
        Assert.Equal("2026014", result.StudentNumber);
    }

    [Fact]
    public void Answer_key_question_count_comes_from_last_marked_row()
    {
        var key = "ABCDEABCDEABCDEABCDEABC"; // 23 soru
        var result = OmrEngine.Read(Photo(new FormFill(key)));

        Assert.Equal(23, result.AnsweredQuestionCount);
        Assert.Equal(key, result.KeyAnswers);
        Assert.Null(result.StudentNumber);
    }

    [Fact]
    public void Multiple_and_faint_marks_are_flagged()
    {
        var result = OmrEngine.Read(Photo(new FormFill("A*C?E-", "1001")));

        Assert.Equal("A*C?E-", result.AnswersFor(6));
        Assert.Contains(result.Warnings, w => w.Contains("belirsiz"));
        Assert.Equal(1, result.UnclearCount);
    }

    [Fact]
    public void Skipped_number_column_becomes_unreadable_digit()
    {
        var result = OmrEngine.Read(Photo(new FormFill("ABCDE", "20 6001")));

        Assert.Equal("20?6001", result.StudentNumber);
        Assert.Contains(result.Warnings, w => w.Contains("numarasının"));
    }

    [Fact]
    public void Four_option_form_is_read()
    {
        var answers = "ABCDDCBAABCD";
        var result = OmrEngine.Read(Photo(new FormFill(answers, "77"), optionCount: 4), optionCount: 4);

        Assert.Equal(answers, result.KeyAnswers);
        Assert.Equal("77", result.StudentNumber);
    }

    [Fact]
    public void Name_box_is_cropped_for_ocr()
    {
        var result = OmrEngine.Read(Photo(new FormFill("AB", "1", "MEHMET KAYA"), rotateDegrees: 5));

        using var crop = SKBitmap.Decode(result.NameImagePng);
        Assert.Equal(1680, crop.Width);  // 170 mm − 2×1 mm iç pay, 10 px/mm
        Assert.Equal(120, crop.Height);

        // Kırpılan bölgede yazı (koyu piksel) bulunmalı
        var darkPixels = 0;
        for (var y = 0; y < crop.Height; y += 2)
            for (var x = 0; x < crop.Width; x += 2)
                if (crop.GetPixel(x, y).Red < 100) darkPixels++;
        Assert.True(darkPixels > 200, $"dark={darkPixels}");
    }

    [Fact]
    public void Non_form_image_is_rejected_with_helpful_message()
    {
        using var bmp = new SKBitmap(800, 600);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.White);
            using var p = new SKPaint { Color = SKColors.Black };
            c.DrawCircle(400, 300, 120, p);
        }
        using var img = SKImage.FromBitmap(bmp);
        var bytes = img.Encode(SKEncodedImageFormat.Png, 100).ToArray();

        var ex = Assert.Throws<OmrException>(() => OmrEngine.Read(bytes));
        Assert.Contains("köşe", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Invalid_file_is_rejected()
    {
        Assert.Throws<OmrException>(() => OmrEngine.Read("bu bir resim değil"u8.ToArray()));
    }

    [Fact]
    public void Exam_specific_form_carries_qr_and_detects_wrong_exam()
    {
        var result = OmrEngine.Read(Photo(new FormFill("ABCD", "1234"), rotateDegrees: 5, examId: 42));

        Assert.NotNull(result.Qr);
        Assert.Equal(42, result.Qr!.ExamId);
        Assert.Null(result.ExamMismatch(42));
        Assert.Contains("#42", result.ExamMismatch(7));
    }

    [Fact]
    public void Generic_form_has_no_qr()
    {
        var result = OmrEngine.Read(Photo(new FormFill("ABCD")));
        Assert.Null(result.Qr);
        Assert.Null(result.ExamMismatch(7));
    }

    [Fact]
    public void Printable_pdf_is_generated()
    {
        var pdf = FormRenderer.RenderPdf(new FormHeader("BIL101", "Final"));
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }
}

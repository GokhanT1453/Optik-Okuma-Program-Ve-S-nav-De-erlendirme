using OptikSinav.Omr;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>Soruları ve optik bölümü aynı kâğıtta olan sınav kâğıdı: üst kısmın çizimi ve fotoğraftan okunması.</summary>
public class QuestionSheetTests
{
    private const string Number = "2024101057";
    private static readonly QuestionSheetHeader Header = new("Deneme Üniversitesi, Bilgisayar Programcılığı Bölümü", "Programlama Dersi Vize Sınavı", 42, "K7QX");

    private static string Answers(int count, int seed) => new(new Random(seed).GetItems("ABCDE-".AsSpan(), count));

    private static SKBitmap Sheet(int count, string answers, string? number = Number, byte pencil = 34) =>
        QuestionSheetRenderer.RenderBitmap(Header, [.. Enumerable.Repeat(5, count)], new QuestionSheetFill(answers, number, "Elif Yılmaz", "A", pencil), dpi: 200);

    [Theory]
    [InlineData(1, 0, 0, false, 0)]
    [InlineData(20, 3, 0.00005, false, 0)]
    [InlineData(20, -5, 0, true, 2)] // ters çekilmiş, gölgeli
    [InlineData(30, 2, 0, false, 1)]
    [InlineData(31, -2, 0.00004, true, 0)]
    [InlineData(47, 4, 0, false, 3)]
    [InlineData(60, 1.5, 0.00005, true, 0)]
    public void Photographed_sheet_is_read(int count, float rotate, float perspective, bool shadow, int turns)
    {
        var answers = Answers(count, seed: count);
        using var sheet = Sheet(count, answers);

        var result = QuestionSheetReader.Read(PhotoSim.Photograph(sheet, rotate, perspective, shadow, turns, scale: 1.05f), count);

        Assert.Equal(answers, result.Answers);
        Assert.Equal(Number, result.StudentNumber);
        Assert.Equal((42, count, "K7QX"), (result.Qr!.ExamId, result.Qr.QuestionCount, result.Qr.Revision));
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData(110, 0.8)]
    [InlineData(130, 1.05)]
    public void Light_pencil_and_small_photo_are_read(byte pencil, float scale)
    {
        var answers = Answers(40, seed: 9);
        using var sheet = Sheet(40, answers, pencil: pencil);

        var result = QuestionSheetReader.Read(PhotoSim.Photograph(sheet, rotateDegrees: 2, quality: 60, scale: scale), 40);

        Assert.Equal((answers, Number), (result.Answers, result.StudentNumber));
    }

    [Fact]
    public void Empty_sheet_has_no_marks_although_letters_are_printed_in_the_bubbles()
    {
        using var sheet = QuestionSheetRenderer.RenderBitmap(Header, [.. Enumerable.Repeat(5, 45)], dpi: 200);

        var result = QuestionSheetReader.Read(PhotoSim.Photograph(sheet, rotateDegrees: -3, shadow: true, scale: 1.05f), 45);

        Assert.Equal(new string('-', 45), result.Answers);
        Assert.Null(result.StudentNumber);
        Assert.Contains("Öğrenci numarası işaretlenmemiş.", result.Warnings);
    }

    [Fact]
    public void Same_option_and_same_digit_everywhere_are_read()
    {
        // Basılı harfin payı kâğıdın kendisinden ölçülür: her soruda aynı şık işaretliyken de ölçü bozulmamalı.
        var answers = new string('B', 25);
        using var sheet = Sheet(25, answers, "1111111111");

        var result = QuestionSheetReader.Read(PhotoSim.Photograph(sheet, rotateDegrees: 1, scale: 1.05f), 25);

        Assert.Equal((answers, "1111111111"), (result.Answers, result.StudentNumber));
    }

    [Fact]
    public void Double_half_and_missing_marks_are_reported()
    {
        using var sheet = Sheet(12, "AB*D?-CDEABC", "20241");

        var result = QuestionSheetReader.Read(PhotoSim.Photograph(sheet, rotateDegrees: 2, scale: 1.05f), 12);

        Assert.Equal("AB*D?-CDEABC", result.Answers);
        Assert.Equal("20241", result.StudentNumber);
        Assert.Contains("1 soruda belirsiz işaret.", result.Warnings);
    }

    [Fact]
    public void Question_count_comes_from_the_code_and_from_the_exam_when_the_code_is_hidden()
    {
        var answers = Answers(35, seed: 3);
        using var sheet = Sheet(35, answers);
        Assert.Equal(answers, QuestionSheetReader.Read(PhotoSim.Photograph(sheet, scale: 1.05f), questionCount: 20).Answers);

        using (var canvas = new SKCanvas(sheet))
        using (var stain = new SKPaint { Color = SKColors.White })
            canvas.DrawRect(SKRect.Create(182 * 200 / 25.4f, 16 * 200 / 25.4f, 60, 60), stain);
        var result = QuestionSheetReader.Read(PhotoSim.Photograph(sheet, scale: 1.05f), questionCount: 35);
        Assert.Equal((answers, (SheetQr?)null), (result.Answers, result.Qr));
        Assert.Contains(result.Warnings, w => w.Contains("QR kod okunamadı"));
    }

    [Fact]
    public void Other_papers_are_rejected()
    {
        using var form = FormRenderer.RenderBitmap(new FormHeader("BP101", "Vize", 42), fill: new FormFill("ABCDE", "2024"));
        Assert.Throws<OmrException>(() => QuestionSheetReader.Read(PhotoSim.Photograph(form), 20));

        // Aynı köşe işaretleri olan ama yuvarlakları bulunmayan kâğıt
        using var frame = new SKBitmap(1654, 2339);
        using (var canvas = new SKCanvas(frame))
        {
            canvas.Clear(SKColors.White);
            canvas.Scale(200 / 25.4f);
            FrameRenderer.Draw(canvas, new SheetQr(SheetQr.FreeformPage, 42, 1, 1, 1), null);
        }
        Assert.Contains("yuvarlaklar bulunamadı", Assert.Throws<OmrException>(() => QuestionSheetReader.Read(PhotoSim.Photograph(frame), 20)).Message);
    }

    [Fact]
    public void Bubbles_and_questions_stay_apart()
    {
        for (var count = 1; count <= QuestionSheetLayout.MaxQuestions; count++)
        {
            var layout = new QuestionSheetLayout(count);
            var bubbles = Enumerable.Range(0, count).SelectMany(q => Enumerable.Range(0, 5).Select(o => layout.AnswerBubble(q, o)))
                .Concat(Enumerable.Range(0, 10).SelectMany(c => Enumerable.Range(0, 10).Select(d => QuestionSheetLayout.NumberBubble(c, d)))).ToList();
            var frame = layout.Frame;
            Assert.All(bubbles, b => Assert.True(b.X - 2 > frame.X && b.X + 2 < frame.Right && b.Y - 2 > frame.Y + 6 && b.Y + 2 < frame.Bottom, $"{count} soru: {b}"));
            Assert.True(layout.ContentTop > frame.Bottom + 3);
            var nearest = bubbles.Min(a => bubbles.Where(b => b != a).Min(b => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y))));
            Assert.True(nearest > 4.8, $"{count} soru: {nearest}");
        }
    }
}

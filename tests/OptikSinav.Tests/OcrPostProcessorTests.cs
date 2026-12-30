using OptikSinav.Omr;

namespace OptikSinav.Tests;

public class OcrPostProcessorTests
{
    [Theory]
    [InlineData("ayşe yılmaz", "AYŞE YILMAZ")]
    [InlineData("  Mehmet   Kaya \n", "MEHMET KAYA")]
    [InlineData("ibrahim çelik", "İBRAHİM ÇELİK")] // Türkçe büyük harf: i → İ
    [InlineData("Ali-Can Öztürk.", "ALI CAN ÖZTÜRK")]
    [InlineData("Zeynep D3mir", "ZEYNEP DMIR")]
    [InlineData("Adı Soyadı: Ayşe Yılmaz", "AYŞE YILMAZ")] // alanın basılı başlığı adın parçası değil
    [InlineData("ÖĞRENCİNİN AD SOYAD\nVedat Kaya", "VEDAT KAYA")]
    public void Cleans_names(string raw, string expected)
    {
        // Not: "Ali" → "ALI" değil "ALİ" olmalı; Türkçe kültürde i→İ
        Assert.Equal(expected.Replace("ALI CAN", "ALİ CAN").Replace("DMIR", "DMİR"), OcrPostProcessor.CleanName(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("~ . , ;")]
    [InlineData("a b")]
    [InlineData("12345")]
    [InlineData("Adı Soyadı: ......")]
    public void Unreadable_names_return_null(string? raw)
    {
        Assert.Null(OcrPostProcessor.CleanName(raw));
    }

    [Theory]
    [InlineData("2026 0O1", "2026001")]
    [InlineData("2O26l4", "202614")]
    [InlineData("Öğrenci No: 2026 001", "2026001")]
    [InlineData("Numarası:20260O1", "2026001")]
    [InlineData("---", null)]
    public void Cleans_digits(string raw, string? expected)
    {
        Assert.Equal(expected, OcrPostProcessor.CleanDigits(raw));
    }

    [Theory]
    [InlineData("2026014", "2026014", "2026014")]   // OMR tam → OMR
    [InlineData("20?6014", "2026014", "2026014")]   // eksik hane OCR ile tamamlanır
    [InlineData("20?6014", "2096714", "20?6014")]   // çelişki → OCR'a güvenilmez
    [InlineData("20?6014", "202614", "20?6014")]    // uzunluk farklı → olduğu gibi
    [InlineData(null, "2026014", "2026014")]        // ızgara boş → OCR
    [InlineData(null, null, null)]
    public void Merges_student_number(string? omr, string? ocr, string? expected)
    {
        Assert.Equal(expected, OcrPostProcessor.MergeStudentNumber(omr, ocr));
    }

    [Fact]
    public void Upload_jpeg_is_downscaled()
    {
        var photo = OmrEngineTests.Photo(new FormFill("ABC"));
        var jpeg = ImageTools.ToJpeg(photo, maxSide: 1000);
        using var bmp = SkiaSharp.SKBitmap.Decode(jpeg);
        Assert.True(Math.Max(bmp.Width, bmp.Height) <= 1000, $"{bmp.Width}x{bmp.Height}");
        Assert.Equal("ABC", OmrEngine.Read(jpeg).KeyAnswers);
    }
}

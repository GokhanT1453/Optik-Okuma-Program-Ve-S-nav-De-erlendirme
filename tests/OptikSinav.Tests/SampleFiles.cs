using OptikSinav.Omr;
using OptikSinav.BLL.Freeform;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>
/// samples/ klasöründeki örnek dosyaları üretir. Normal test çalışmasında hiçbir şey yapmaz; yalnızca
/// OPTIKSINAV_SAMPLES ortam değişkeni bir klasör gösteriyorsa yazar:
///   $env:OPTIKSINAV_SAMPLES = "samples"; dotnet test --filter SampleFiles
/// Serbest kâğıt fotoğrafları QR koddaki sınav numarasına bağlıdır: OPTIKSINAV_SAMPLE_EXAMID (varsayılan 1).
/// </summary>
public class SampleFiles
{
    [Fact]
    public void Generate()
    {
        var dir = Environment.GetEnvironmentVariable("OPTIKSINAV_SAMPLES");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);

        // --- Optik form
        const string key = "BDACEABDCECABEDDEBAC";
        File.WriteAllBytes(Path.Combine(dir, "optik-form-bos.pdf"), FormRenderer.RenderPdf(new FormHeader("BIL101 - Programlamaya Giriş", "1. Ara Sınav")));
        File.WriteAllBytes(Path.Combine(dir, "foto-01-cevap-anahtari.jpg"), OmrEngineTests.Photo(new FormFill(key), rotateDegrees: 4, scale: 1.0f));
        File.WriteAllBytes(Path.Combine(dir, "foto-02-ogrenci-2026001-tam.jpg"), OmrEngineTests.Photo(new FormFill(key, "2026001", "AYŞE YILMAZ"), rotateDegrees: -6, perspective: 0.00008f, shadow: true, scale: 0.95f));
        File.WriteAllBytes(Path.Combine(dir, "foto-03-ogrenci-2026002-cift-isaret.jpg"), OmrEngineTests.Photo(new FormFill("BDA*EABDCECAEEDDEB--", "2026002", "MEHMET KAYA"), rotateDegrees: 3, scale: 1.0f));
        File.WriteAllBytes(Path.Combine(dir, "foto-04-ogrenci-ad-yok.jpg"), OmrEngineTests.Photo(new FormFill(key, "2026004"), rotateDegrees: 2, scale: 1.0f));
        File.WriteAllBytes(Path.Combine(dir, "foto-05-ogrenci-belirsiz-isaret.jpg"), OmrEngineTests.Photo(new FormFill("BDACEAB?CECABEDDEBAC", "2026006", "ELİF ŞAHİN"), quarterTurns: 2, scale: 1.0f));

        // --- Üniversite vize / final formları (yazdırılıp hemen kullanılabilir; sistemin okuduğu form)
        var uni = Path.Combine(dir, "universite");
        Directory.CreateDirectory(uni);
        foreach (var (file, title) in new[] { ("vize", "VİZE (ARA SINAV)"), ("final", "FİNAL SINAVI"), ("butunleme", "BÜTÜNLEME SINAVI") })
        {
            var header = new FormHeader("Ders: ........................................................", title);
            File.WriteAllBytes(Path.Combine(uni, $"optik-form-{file}.pdf"), FormRenderer.RenderPdf(header));
            File.WriteAllBytes(Path.Combine(uni, $"optik-form-{file}-4-sik.pdf"), FormRenderer.RenderPdf(header, optionCount: 4));
            if (file != "butunleme")
                File.WriteAllBytes(Path.Combine(uni, $"onizleme-{file}.png"), FormRenderer.RenderPng(header, dpi: 90));
        }

        // --- Serbest sınav kâğıdı (senaryo 2)
        var examId = int.TryParse(Environment.GetEnvironmentVariable("OPTIKSINAV_SAMPLE_EXAMID"), out var id) ? id : 1;
        var free = Path.Combine(dir, "serbest");
        Directory.CreateDirectory(free);

        var pdf = FreeformTestExam.CreatePdf();
        File.WriteAllBytes(Path.Combine(free, "ornek-sinav-ogretmen.pdf"), pdf);
        File.WriteAllBytes(Path.Combine(free, "ornek-okumaya-hazir.pdf"), PdfStamper.Stamp(pdf, examId,
            [new StampCopy(PdfStamper.TeacherCopy, null), new StampCopy(1, new FrameIdentity("2026010", "Deniz Arslan")), new StampCopy(2, null)]));
        var boxes = QuestionMapExtractor.Extract(pdf, 5).ToOptionBoxes();

        void Write(string name, int copy, int page, FrameIdentity? identity, (int Q, char L, string Mark)[] marks, float rotate, bool shadow = false)
        {
            var draw = marks.Select(m => (boxes.Single(b => b.QuestionIndex == m.Q && b.Letter == m.L), m.Mark));
            using var sheet = FreeformTestExam.RenderSheet(page, new SheetQr(SheetQr.FreeformPage, examId, copy, page, 2), identity, draw);
            File.WriteAllBytes(Path.Combine(free, name), PhotoSim.Photograph(sheet, rotate, shadow ? 0.00008f : 0, shadow, scale: 0.97f));
        }

        var teacher = new FrameIdentity(null, "ÖĞRETMEN KOPYASI — boş kâğıt / cevap anahtarı");
        (int, char, string)[] keyMarks = [(0, 'B', "circle"), (1, 'B', "circle"), (2, 'C', "circle"), (3, 'C', "circle"), (4, 'B', "circle"), (5, 'C', "circle")];
        (int, char, string)[] studentMarks = [(0, 'B', "circle"), (1, 'A', "cross"), (2, 'C', "circle"), (3, 'C', "circle"), (4, 'D', "circle"), (5, 'C', "cross")];

        Write($"sinav{examId}-01-bos-sayfa1.jpg", 0, 1, teacher, [], 2);
        Write($"sinav{examId}-02-bos-sayfa2.jpg", 0, 2, teacher, [], -2);
        Write($"sinav{examId}-03-anahtar-sayfa1.jpg", 0, 1, teacher, keyMarks, -3);
        Write($"sinav{examId}-04-anahtar-sayfa2.jpg", 0, 2, teacher, keyMarks, 3);
        Write($"sinav{examId}-05-ogrenci1-sayfa1.jpg", 1, 1, new FrameIdentity("2026010", "Deniz Arslan"), studentMarks, -5, shadow: true);
        Write($"sinav{examId}-06-ogrenci1-sayfa2.jpg", 1, 2, new FrameIdentity("2026010", "Deniz Arslan"), studentMarks, 4, shadow: true);

        // Okumaya hazır sayfanın önizlemesi (çerçeve, QR, kimlik satırı)
        using var preview = FreeformTestExam.RenderSheet(1, new SheetQr(SheetQr.FreeformPage, examId, 1, 1, 2), new FrameIdentity("2026010", "Deniz Arslan"), [], dpi: 110);
        using var image = SKImage.FromBitmap(preview);
        File.WriteAllBytes(Path.Combine(free, "okumaya-hazir-sayfa-onizleme.png"), image.Encode(SKEncodedImageFormat.Png, 100).ToArray());
    }

    /// <summary>
    /// Kayıtlı şablon denemesi için "başka kurumların" formları (samples/sablon): pembe baskılı yayınevi formu ve
    /// köşe işaretli siyah okul formu; boş form (şablon oluşturmak için), cevap anahtarı ve öğrenci fotoğrafları.
    /// </summary>
    [Fact]
    public void GenerateTemplateSamples()
    {
        var dir = Environment.GetEnvironmentVariable("OPTIKSINAV_SAMPLES");
        if (string.IsNullOrEmpty(dir)) return;
        var outDir = Path.Combine(dir, "sablon");
        Directory.CreateDirectory(outDir);

        static byte[] Png(SKBitmap bmp)
        {
            using var img = SKImage.FromBitmap(bmp);
            return img.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        }

        // Pembe yayınevi formu: 50 soru (A-E), 8 haneli numara
        const string pinkKey = "ABCDEEDCBAABCDEBCDEAEDCBACCCCC"; // 30 soru
        using (var blank = ForeignForms.Render(ForeignForms.Kind.Pink))
        {
            File.WriteAllBytes(Path.Combine(outDir, "pembe-form-bos-tarama.png"), Png(blank));
            File.WriteAllBytes(Path.Combine(outDir, "pembe-01-bos-form-foto.jpg"), PhotoSim.Photograph(blank, rotateDegrees: 2, scale: 0.92f));
        }
        void Pink(string name, string answers, string? number, float rotate, int turns = 0, bool shadow = false)
        {
            using var bmp = ForeignForms.Render(ForeignForms.Kind.Pink, answers, number);
            File.WriteAllBytes(Path.Combine(outDir, name), PhotoSim.Photograph(bmp, rotate, shadow ? 0.00007f : 0, shadow, turns, scale: 0.9f));
        }
        Pink("pembe-02-cevap-anahtari.jpg", pinkKey, null, -3);
        Pink("pembe-03-ogrenci-2026003.jpg", "ABCDEEDCBAABCDEBCDEAEDCBACCCC-", "2026003", 4, shadow: true);
        Pink("pembe-04-ogrenci-2026021-ters.jpg", "ABCDAEDCBAABCDEBCDEAEDCBAACCCC", "2026021", 3, turns: 2);
        Pink("pembe-05-ogrenci-2026022-cift-isaret.jpg", "ABCDEEDCB*ABCDEBCDEAEDCBACCCCC", "2026022", -5);

        // Siyah okul formu: köşe işaretli, şıklar alt alta, 30 soru (A-D), 6 haneli numara
        const string blackKey = "ABCDDCBAABCDABDCBADCBACDABDCAB";
        using (var blank = ForeignForms.Render(ForeignForms.Kind.Black))
            File.WriteAllBytes(Path.Combine(outDir, "siyah-01-bos-form-foto.jpg"), PhotoSim.Photograph(blank, rotateDegrees: -2, scale: 0.95f));
        void Black(string name, string answers, string? number, float rotate, int turns = 0)
        {
            using var bmp = ForeignForms.Render(ForeignForms.Kind.Black, answers, number);
            File.WriteAllBytes(Path.Combine(outDir, name), PhotoSim.Photograph(bmp, rotate, 0.00006f, false, turns, scale: 0.92f));
        }
        Black("siyah-02-cevap-anahtari.jpg", blackKey, null, 3);
        Black("siyah-03-ogrenci-904512.jpg", "ABCDDCBAABCD-ABDCBADCBACDABDCA", "904512", -4);
        Black("siyah-04-ogrenci-271828-yan.jpg", blackKey, "271828", 2, turns: 1);
    }
}

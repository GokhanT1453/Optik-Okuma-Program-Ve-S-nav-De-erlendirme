using OptikSinav.Omr.Templates;
using SkiaSharp;

namespace OptikSinav.Omr;

/// <summary>
/// Soruları ve optik bölümü aynı kâğıtta olan sınav kâğıdının ilk sayfasını okur (<see cref="QuestionSheetLayout"/>).
///  1. Köşe işaretleriyle hizalama; soru sayısı QR koddan (okunamazsa sınavdan)
///  2. Her yuvarlak grubu için küçük kaydırma düzeltmesi: köşeler kâğıdın altında ve üstünde, yuvarlaklar arada; kâğıt kıvrıksa kayar
///  3. Doluluk: yuvarlağın içinde harf basılı olduğundan boş yuvarlak da biraz koyudur. Harfin ne kadar koyu çıktığı fotoğraftan
///     fotoğrafa değişir; çoğu boş olan yuvarlakların tamamından ölçülüp çıkarılır. Kalem işareti hem alanı kaplar hem yuvarlağı
///     bütünüyle koyulaştırır; ikisinden zayıf olanına bakılır ki kalın çıkmış bir harf işaret sanılmasın.
/// </summary>
public static class QuestionSheetReader
{
    private const double Radius = QuestionSheetLayout.BubbleRadius;

    /// <summary>Basılı yuvarlakların ortanca halka puanı (<see cref="TemplateScoring.RingScore"/>) bunun altındaysa orada yuvarlak yoktur.</summary>
    private const double MinRingScore = 6;

    /// <summary>Doldurulmuş yuvarlağın boş yuvarlaktan en az ne kadar koyu olması beklenir (kâğıt tonunun oranı; silik kurşun kalem).</summary>
    private const double MarkTone = 0.3;

    private const string Retake = "Kâğıdın ilk sayfasının tamamı ve dört köşedeki siyah kareler görünecek şekilde, düz ve iyi ışıkta yeniden çekin.";

    /// <summary>Harflerin ve rakamların, doluluğun ölçüldüğü bölgede kapladığı oran (kusursuz baskıda).</summary>
    private static readonly Lazy<Dictionary<char, double>> Coverage = new(MeasureLetters);

    private sealed record Bubble(PointMm Center, char Letter, int Item, int Choice);

    /// <param name="questionCount">Sınavın soru sayısı; kâğıttaki QR kod okunamazsa kullanılır.</param>
    /// <param name="optionCount">Sorulardaki en çok şık sayısı.</param>
    /// <param name="optionCounts">Soru başına basılı şık sayısı; verilmezse her soruda optionCount şık aranır.</param>
    public static OmrReadResult Read(byte[] imageBytes, int questionCount, int optionCount = QuestionSheetLayout.MaxOptions, IReadOnlyList<int>? optionCounts = null) =>
        Read(GrayImage.Decode(imageBytes), questionCount, optionCount, optionCounts);

    public static OmrReadResult Read(GrayImage image, int questionCount, int optionCount = QuestionSheetLayout.MaxOptions, IReadOnlyList<int>? optionCounts = null)
    {
        var sheet = SheetGeometry.Register(image, SheetLayouts.QuestionSheet);
        var qr = sheet.ReadQr(QuestionSheetLayout.QrRect);
        if (qr is not null && qr.Kind != SheetQr.QuestionSheet) throw new OmrException("Bu, sınavın kâğıdı değil (QR kod tanınmadı).");
        var layout = new QuestionSheetLayout(qr?.QuestionCount ?? questionCount);
        int OptionsOf(int q) => optionCounts?.Count == layout.QuestionCount ? Math.Min(optionCounts[q], optionCount) : optionCount;

        // --- Yuvarlak grupları: numara alanı ve cevap sütunlarının en çok 10 soruluk parçaları
        var groups = new List<List<Bubble>>
        {
            (from c in Enumerable.Range(0, QuestionSheetLayout.NumberColumns)
             from d in Enumerable.Range(0, 10)
             select new Bubble(QuestionSheetLayout.NumberBubble(c, d), (char)('0' + d), -1 - c, d)).ToList()
        };
        for (var q = 0; q < layout.QuestionCount; q++)
        {
            if (q % layout.Rows % 10 == 0) groups.Add([]);
            for (var o = 0; o < OptionsOf(q); o++) groups[^1].Add(new Bubble(layout.AnswerBubble(q, o), (char)('A' + o), q, o));
        }

        var raw = new List<(Bubble Bubble, double Fill, double Tone)>();
        var rings = new List<double>();
        var shift = (Dx: 0.0, Dy: 0.0);
        foreach (var group in groups)
        {
            if (group.Count >= 3 * optionCount) shift = FindShift(image, sheet.H, group); // birkaç yuvarlakta önceki grubunki geçerli
            foreach (var b in group)
            {
                double x = b.Center.X + shift.Dx, y = b.Center.Y + shift.Dy;
                raw.Add((b, sheet.Fill(new PointMm(x, y), Radius), TemplateScoring.Darkness(image, sheet.H.Map, x, y, Radius, Radius)));
                rings.Add(Ring(image, sheet.H, b, shift));
            }
        }
        if (Median(rings) < MinRingScore) throw new OmrException("Kâğıdın üst kısmındaki yuvarlaklar bulunamadı. " + Retake);

        // --- Basılı harfin payı çıkarılır
        var area = Blanks(raw.Select(r => (r.Bubble.Letter, r.Fill)).ToList(), slack: 0.15);
        var tone = Blanks(raw.Select(r => (r.Bubble.Letter, r.Tone)).ToList(), slack: 0.08);
        var fills = raw.ToDictionary(r => (r.Bubble.Item, r.Bubble.Choice), r =>
        {
            var blank = Math.Min(0.6, area[r.Bubble.Letter]);
            return Math.Clamp(Math.Min((r.Fill - blank) / (1 - blank), (r.Tone - tone[r.Bubble.Letter]) / MarkTone), 0, 1);
        });
        var quiet = fills.Values.Where(f => f < 0.4).ToList();
        var emptyLimit = Math.Clamp(4 * Math.Sqrt(quiet.Sum(f => f * f) / Math.Max(1, quiet.Count)), MarkClassifier.EmptyThreshold, 0.35);

        (int Mark, double Margin) Classify(int item, int choices) =>
            MarkClassifier.Classify([.. Enumerable.Range(0, choices).Select(c => fills[(item, c)])], emptyLimit);

        var warnings = new List<string>();
        var margins = new List<double>();
        var answers = new char[layout.QuestionCount];
        for (var q = 0; q < answers.Length; q++)
        {
            var (mark, margin) = Classify(q, OptionsOf(q));
            answers[q] = mark >= 0 ? (char)('A' + mark) : (char)-mark;
            margins.Add(margin);
        }

        var digits = new char?[QuestionSheetLayout.NumberColumns];
        for (var c = 0; c < digits.Length; c++)
        {
            var (mark, margin) = Classify(-1 - c, 10);
            digits[c] = mark >= 0 ? (char)('0' + mark) : mark == -'-' ? null : '?';
            if (mark != -'-') margins.Add(margin);
        }
        var number = MarkClassifier.BuildNumber(digits);
        if (number is null) warnings.Add("Öğrenci numarası işaretlenmemiş.");
        else if (number.Contains('?')) warnings.Add("Öğrenci numarasının bazı haneleri okunamadı.");

        // Hizalama tutmadıysa çok sayıda belirsiz işaret çıkar: tahmin etmek yerine yeni fotoğraf istenir.
        var unclear = answers.Count(c => c == '?');
        if (unclear > Math.Max(5, answers.Length * 0.3)) throw new OmrException("Kâğıt doğru hizalanamadı. " + Retake);
        if (unclear > 0) warnings.Add($"{unclear} soruda belirsiz işaret.");
        if (qr is null) warnings.Add("QR kod okunamadı; kâğıdın bu sınava ait olduğunu denetleyin.");

        return new OmrReadResult
        {
            Answers = new string(answers),
            StudentNumber = number,
            Confidence = Math.Round(Math.Clamp(margins.Min(), 0, 1), 3),
            Qr = qr,
            NameImagePng = sheet.CropPng(QuestionSheetLayout.NameArea),
            NumberImagePng = sheet.CropPng(QuestionSheetLayout.NumberWriteBox),
            Warnings = warnings
        };
    }

    /// <summary>
    /// Boş yuvarlağın bu fotoğraftaki ölçüsü, harf harf. Aynı harfin yuvarlaklarının ortancası alınır; harf az sayıda varsa veya
    /// ortanca baskının bütünündeki orandan belirgin yüksekse (o şık çoğu soruda işaretliyse) bütünün oranı kullanılır.
    /// </summary>
    private static Dictionary<char, double> Blanks(List<(char Letter, double Value)> measured, double slack)
    {
        var strength = Median(measured.Select(m => m.Value / Coverage.Value[m.Letter]));
        return measured.GroupBy(m => m.Letter).ToDictionary(g => g.Key, g =>
        {
            var expected = strength * Coverage.Value[g.Key];
            var own = Median(g.Select(m => m.Value));
            return g.Count() >= 8 && own < expected + slack ? own : expected;
        });
    }

    /// <summary>Grubun basılı yuvarlaklara en iyi oturduğu kayma. Arama yarım satırdan kısadır; komşu satıra oturmaz.</summary>
    private static (double Dx, double Dy) FindShift(GrayImage image, Homography h, List<Bubble> group)
    {
        var best = (Dx: 0.0, Dy: 0.0);
        foreach (var (span, step) in new[] { (1.6, 0.4), (0.4, 0.1) })
        {
            var center = best;
            var top = double.MinValue;
            for (var ox = -span; ox <= span + 1e-9; ox += step)
                for (var oy = -span; oy <= span + 1e-9; oy += step)
                {
                    var at = (Dx: center.Dx + ox, Dy: center.Dy + oy);
                    // İşaretli yuvarlaklar eksi puan alır; kaymayı etkilemesinler.
                    var score = group.Sum(b => Math.Max(0, Ring(image, h, b, at)));
                    if (score > top) (top, best) = (score, at);
                }
        }
        return best;
    }

    private static double Ring(GrayImage image, Homography h, Bubble b, (double Dx, double Dy) shift) =>
        TemplateScoring.RingScore(image, h.Map, b.Center.X + shift.Dx, b.Center.Y + shift.Dy, Radius, Radius);

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    private static Dictionary<char, double> MeasureLetters()
    {
        const int scale = 40, size = (int)(2 * Radius) * scale;
        var (regular, _) = QuestionSheetRenderer.Typefaces();
        return "0123456789ABCDE".ToDictionary(c => c, c =>
        {
            using var bitmap = new SKBitmap(size, size);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                canvas.Scale(scale);
                QuestionSheetRenderer.DrawLetter(canvas, regular, c, (float)Radius, (float)Radius, SKColors.Black);
            }
            var dark = bitmap.Pixels.Select(p => p.Red < 128).ToArray();
            return Math.Max(0.02, TemplateScoring.FillFraction(dark, size, size, (x, y) => (x * scale, y * scale), Radius, Radius, Radius, Radius));
        });
    }
}

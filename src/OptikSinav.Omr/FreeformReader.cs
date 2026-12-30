namespace OptikSinav.Omr;

/// <summary>Öğretmenin sınav kâğıdında bir seçenek harfinin ("A)", "B)"…) yeri: sayfa ve harf kutusu (mm).</summary>
public sealed record OptionBox(int QuestionIndex, char Letter, int Page, RectMm Label);

/// <summary>Bir sayfa fotoğrafının hizalanmış ve düzleştirilmiş hali.</summary>
public sealed class FreeformPageScan
{
    public required SheetQr Qr { get; init; }

    /// <summary>Sayfanın 5 px/mm düzleştirilmiş gri görüntüsü (1050×1485).</summary>
    public required GrayImage Raster { get; init; }

    /// <summary>Düzleştirilmiş görüntünün mürekkep maskesi (uyarlamalı eşikleme).</summary>
    public required bool[] Ink { get; init; }

    /// <summary>Kimlik satırındaki el yazısı ad-soyad ve numara (OCR / insan kontrolü için).</summary>
    public required byte[] NameImagePng { get; init; }
    public required byte[] NumberImagePng { get; init; }
}

public sealed class FreeformReadResult
{
    /// <summary>Ortak OMR biçiminde cevaplar (soru sırasıyla): A-E, '-' boş, '*' çoklu, '?' belirsiz.</summary>
    public required string Answers { get; init; }
    public double Confidence { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Soru başına seçeneklerin "fazladan mürekkep" puanları (mm²) — hata ayıklama ve görselleştirme için.</summary>
    public IReadOnlyList<double[]> Scores { get; init; } = [];
}

/// <summary>
/// Serbest sınav kâğıdı okuyucu (senaryo 2). Öğrenci kendi sınav kâğıdında şıkkın harfini yuvarlak içine alır,
/// üzerine çarpı/tik atar veya karalar.
///
/// İlke: "ilk okutulan kâğıda göre okuma". Önce aynı sayfanın BOŞ kopyası okutulur ve referans (baseline) olarak
/// saklanır. Öğrenci sayfası aynı çerçeveyle hizalanır; boş kâğıtta olmayan mürekkep, seçenek harfinin
/// çevresinde aranır. Seçeneklerin yeri öğretmenin PDF'inin metin katmanından bilinir (OCR gerekmez).
/// </summary>
public static class FreeformReader
{
    private const int Px = FreeformLayout.RasterPxPerMm;
    private const double PxArea = Px * Px;

    // Eşikler: harfin çevresindeki fazladan mürekkep alanı (mm²), soru medyanı çıkarıldıktan sonra.
    // 0,5 mm kalemle harfin etrafına çizilen yuvarlak ≈ 6-9 mm², harf üzerine çarpı ≈ 2-4 mm².
    public const double MarkedArea = 1.4;
    public const double FaintArea = 0.6;

    // Seçenek harfinin çevresinde aranan bölge (mm): harfin etrafındaki yuvarlak ve üzerindeki işaretler.
    private const double RoiLeft = 3.0, RoiRight = 4.0, RoiVertical = 2.2;

    /// <summary>Boş kâğıt maskesi ne kadar genişletilir (piksel): fotoğraflar arası ~1 mm hizalama farkını tolere eder.</summary>
    private const int BaselineDilation = 5;

    public static FreeformPageScan ScanPage(byte[] imageBytes) => ScanPage(GrayImage.Decode(imageBytes));

    public static FreeformPageScan ScanPage(GrayImage image)
    {
        var sheet = SheetGeometry.Register(image, SheetLayouts.FreeformFrame);

        var qr = sheet.ReadQr(FreeformLayout.QrRect)
                 ?? throw new OmrException("Kâğıdın sol kenarındaki QR kod okunamadı. QR kodun net ve gölgesiz göründüğü bir fotoğraf çekin.");
        if (qr.Kind != SheetQr.FreeformPage)
            throw new OmrException("Bu bir serbest sınav kâğıdı değil (QR kod tanınmadı).");

        var (pixels, w, h) = sheet.Sample(new RectMm(0, 0, FreeformLayout.PageWidth, FreeformLayout.PageHeight), Px);
        var raster = new GrayImage(w, h, pixels);

        return new FreeformPageScan
        {
            Qr = qr,
            Raster = raster,
            Ink = raster.AdaptiveThreshold(15 * Px | 1),
            NameImagePng = sheet.CropPng(FreeformLayout.NameWriteArea),
            NumberImagePng = sheet.CropPng(FreeformLayout.NumberWriteArea)
        };
    }

    /// <summary>Boş kâğıt taramasından referans mürekkep maskesi üretir (PNG olarak saklanır).</summary>
    public static byte[] BuildBaseline(FreeformPageScan blank)
    {
        var gray = new byte[blank.Ink.Length];
        for (var i = 0; i < gray.Length; i++) gray[i] = blank.Ink[i] ? (byte)0 : (byte)255;
        return GrayImage.EncodePng(blank.Raster.Width, blank.Raster.Height, gray);
    }

    public static bool[] DecodeBaseline(byte[] png)
    {
        var image = GrayImage.Decode(png, maxSide: 4000);
        if (image.Width != FreeformLayout.RasterWidth || image.Height != FreeformLayout.RasterHeight)
            throw new OmrException("Boş kâğıt referansı bozuk; boş kâğıdı yeniden okutun.");
        return image.Pixels.Select(p => p < 128).ToArray();
    }

    /// <summary>
    /// Bir öğrencinin (veya cevap anahtarının) tüm sayfalarını okur.
    /// <paramref name="pages"/>: her sayfa için tarama ve o sayfanın boş kâğıt maskesi.
    /// </summary>
    public static FreeformReadResult ReadAnswers(
        IReadOnlyList<(FreeformPageScan Scan, bool[] Baseline)> pages,
        IReadOnlyList<OptionBox> options,
        int questionCount)
    {
        var warnings = new List<string>();
        var byPage = new Dictionary<int, PageData>();

        foreach (var (scan, baseline) in pages)
        {
            var dilated = Dilate(baseline, FreeformLayout.RasterWidth, FreeformLayout.RasterHeight, BaselineDilation);

            // Hizalama kontrolü: basılı metnin büyük kısmı boş kâğıttaki yerine denk gelmeli.
            var match = MatchRatio(scan.Ink, dilated);
            if (match < 0.6)
                throw new OmrException($"Sayfa {scan.Qr.Page} boş kâğıtla eşleştirilemedi (uyum %{match * 100:0}). Kâğıdı düz tutup tüm köşeler görünecek şekilde yeniden çekin.");

            byPage[scan.Qr.Page] = new PageData(scan.Ink, baseline, dilated);
        }

        var answers = new char[questionCount];
        var scores = new List<double[]>(questionCount);
        var margins = new List<double>();

        for (var q = 0; q < questionCount; q++)
        {
            var opts = options.Where(o => o.QuestionIndex == q).OrderBy(o => o.Letter).ToList();
            if (opts.Count == 0)
            {
                answers[q] = '?';
                scores.Add([]);
                continue;
            }

            var raw = new double[opts.Count];
            for (var i = 0; i < opts.Count; i++)
            {
                if (!byPage.TryGetValue(opts[i].Page, out var page))
                    throw new OmrException($"{opts[i].Page}. sayfa okutulmadı. Kâğıdın tüm sayfalarını çekin.");
                raw[i] = ExtraInkArea(page, opts[i].Label);
            }

            // Hizalama artığı (harf kenarlarında kalan ince izler) tüm seçeneklerde benzerdir; medyanı çıkarınca
            // yalnızca gerçek işaret öne çıkar.
            var median = Median(raw);
            var s = raw.Select(v => Math.Max(0, v - median)).ToArray();
            scores.Add(s);

            var (mark, margin) = Classify(s);
            answers[q] = mark >= 0 ? opts[mark].Letter : (char)(-mark);
            margins.Add(margin);
        }

        var unclear = answers.Count(c => c == '?');
        if (unclear > 0) warnings.Add($"{unclear} soruda belirsiz işaret.");
        var multiple = answers.Count(c => c == '*');
        if (multiple > 0) warnings.Add($"{multiple} soruda birden fazla şık işaretlenmiş.");

        return new FreeformReadResult
        {
            Answers = new string(answers),
            Confidence = Math.Round(margins.Count == 0 ? 0 : Math.Clamp(margins.Min(), 0, 1), 3),
            Warnings = warnings,
            Scores = scores
        };
    }

    internal static (int Mark, double Margin) Classify(double[] s)
    {
        var order = Enumerable.Range(0, s.Length).OrderByDescending(i => s[i]).ToArray();
        var b1 = s[order[0]];
        var b2 = s.Length > 1 ? s[order[1]] : 0;

        if (b1 < FaintArea) return (-'-', 1 - b1 / FaintArea * 0.5);
        if (b1 < MarkedArea) return (-'?', 0);
        if (b2 >= MarkedArea && b2 >= 0.5 * b1) return (-'*', 0.6);
        if (b2 >= FaintArea && b2 >= 0.5 * b1) return (-'?', 0); // iki aday birbirine çok yakın
        return (order[0], Math.Clamp((b1 - b2) / (2 * MarkedArea), 0, 1));
    }

    private sealed record PageData(bool[] Ink, bool[] Blank, bool[] BlankDilated);

    /// <summary>
    /// Seçenek harfinin çevresine öğrencinin eklediği mürekkep (mm²), iki bölgede ölçülür:
    ///  • Harf kutusunun DIŞI (yuvarlak içine alma): boş kâğıtta ~1 mm yakınında mürekkep olmayan pikseller.
    ///  • Harf kutusunun İÇİ (çarpı, tik, karalama): mürekkep MİKTARI farkı. Harfin kendi çizgileri burada
    ///    konumdan bağımsız sayılır; küçük hizalama kayması sonucu değiştirmez.
    /// </summary>
    private static double ExtraInkArea(PageData page, RectMm label)
    {
        var inner = PxRect(label.X - 0.6, label.Y - 0.6, label.Right + 0.6, label.Bottom + 0.6);
        var outer = PxRect(label.X - RoiLeft, label.Y - RoiVertical, label.Right + RoiRight, label.Bottom + RoiVertical);

        int ringExtra = 0, innerInk = 0, innerBlank = 0;
        for (var y = outer.Y0; y <= outer.Y1; y++)
        {
            var row = y * FreeformLayout.RasterWidth;
            for (var x = outer.X0; x <= outer.X1; x++)
            {
                var i = row + x;
                if (x >= inner.X0 && x <= inner.X1 && y >= inner.Y0 && y <= inner.Y1)
                {
                    if (page.Ink[i]) innerInk++;
                    if (page.Blank[i]) innerBlank++;
                }
                else if (page.Ink[i] && !page.BlankDilated[i])
                {
                    ringExtra++;
                }
            }
        }
        return (ringExtra + Math.Max(0, innerInk - innerBlank)) / PxArea;
    }

    private static (int X0, int Y0, int X1, int Y1) PxRect(double x0, double y0, double x1, double y1) =>
        (Math.Max(0, (int)(x0 * Px)), Math.Max(0, (int)(y0 * Px)),
         Math.Min(FreeformLayout.RasterWidth - 1, (int)(x1 * Px)), Math.Min(FreeformLayout.RasterHeight - 1, (int)(y1 * Px)));

    /// <summary>Öğrenci sayfasındaki mürekkebin ne kadarının boş kâğıttaki basılı içerikle örtüştüğü.</summary>
    private static double MatchRatio(bool[] ink, bool[] baseline)
    {
        long total = 0, inside = 0;
        for (var i = 0; i < ink.Length; i++)
        {
            if (!ink[i]) continue;
            total++;
            if (baseline[i]) inside++;
        }
        return total == 0 ? 0 : (double)inside / total;
    }

    /// <summary>Kare yapı elemanıyla genişletme (ayrılabilir, iki geçiş).</summary>
    private static bool[] Dilate(bool[] mask, int width, int height, int radius)
    {
        var tmp = new bool[mask.Length];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var last = -radius - 1;
            for (var x = 0; x < width + radius; x++)
            {
                if (x < width && mask[row + x]) last = x;
                var target = x - radius;
                if (target >= 0 && target < width && x - last <= 2 * radius) tmp[row + target] = true;
            }
        }
        var result = new bool[mask.Length];
        for (var x = 0; x < width; x++)
        {
            var last = -radius - 1;
            for (var y = 0; y < height + radius; y++)
            {
                if (y < height && tmp[y * width + x]) last = y;
                var target = y - radius;
                if (target >= 0 && target < height && y - last <= 2 * radius) result[target * width + x] = true;
            }
        }
        return result;
    }

    internal static double Median(double[] values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        var n = sorted.Length;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
    }
}

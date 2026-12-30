namespace OptikSinav.Omr;

/// <summary>Bir kâğıt türünün hizalama düzeni: köşe işaretleri, yön işareti ve QR alanı (mm).</summary>
public sealed record SheetLayout(
    PointMm[] MarkerCenters,
    double MarkerSize,
    PointMm OrientationMark,
    double OrientationMarkSize,
    PointMm[] OrientationAntiMarks,
    RectMm QrRect);

public static class SheetLayouts
{
    /// <summary>Sistemin optik cevap formu (FormLayout).</summary>
    public static readonly SheetLayout OpticalForm = new(
        FormLayout.MarkerCenters, FormLayout.MarkerSize,
        FormLayout.OrientationMark, FormLayout.OrientationMarkSize, FormLayout.OrientationAntiMarks,
        FormLayout.QrRect);

    /// <summary>Öğretmenin kendi sınav kâğıdının kenar boşluklarına basılan çerçeve (FreeformLayout).</summary>
    public static readonly SheetLayout FreeformFrame = new(
        FreeformLayout.MarkerCenters, FreeformLayout.MarkerSize,
        FreeformLayout.OrientationMark, FreeformLayout.OrientationMarkSize, FreeformLayout.OrientationAntiMarks,
        FreeformLayout.QrRect);

    /// <summary>Soruları ve optik bölümü aynı kâğıtta olan sınav kâğıdı (QuestionSheetLayout); köşeleri serbest kâğıtla aynıdır.</summary>
    public static readonly SheetLayout QuestionSheet = FreeformFrame with { QrRect = QuestionSheetLayout.QrRect };
}

/// <summary>Fotoğrafın forma hizalanmış hali: homografi (mm → piksel) ve mürekkep maskesi.</summary>
public sealed class SheetRegistration
{
    public required GrayImage Image { get; init; }
    public required Homography H { get; init; }
    public required bool[] Dark { get; init; }

    public double Fill(PointMm center, double radius) =>
        SheetGeometry.MeasureFill(H, Dark, Image.Width, Image.Height, center, radius);

    /// <summary>Form bölgesini perspektifi düzeltilmiş gri piksel dizisi olarak örnekler.</summary>
    public (byte[] Pixels, int Width, int Height) Sample(RectMm rect, double pxPerMm)
    {
        var w = (int)Math.Round(rect.Width * pxPerMm);
        var h = (int)Math.Round(rect.Height * pxPerMm);
        var pixels = new byte[w * h];
        for (var v = 0; v < h; v++)
            for (var u = 0; u < w; u++)
            {
                var (x, y) = H.Map(rect.X + (u + 0.5) / pxPerMm, rect.Y + (v + 0.5) / pxPerMm);
                pixels[v * w + u] = Image.SampleBilinear(x, y);
            }
        return (pixels, w, h);
    }

    public byte[] CropPng(RectMm rect, double pxPerMm = 10)
    {
        var (pixels, w, h) = Sample(rect, pxPerMm);
        return GrayImage.EncodePng(w, h, pixels);
    }

    /// <summary>Düzende tanımlı alandaki QR kodu okur (kenar boşluğu payıyla, 12 px/mm).</summary>
    public SheetQr? ReadQr(RectMm qrRect)
    {
        var area = new RectMm(qrRect.X - 3, qrRect.Y - 3, qrRect.Width + 6, qrRect.Height + 6);
        var (pixels, w, h) = Sample(area, 12);
        return SheetQr.TryParse(QrCodes.Decode(pixels, w, h));
    }
}

/// <summary>Köşe işareti tabanlı hizalama: optik form ve serbest kâğıt çerçevesi aynı algoritmayı kullanır.</summary>
public static class SheetGeometry
{
    private static readonly (double X, double Y)[] SampleOffsets = BuildSampleOffsets();

    /// <summary>
    /// Fotoğrafı düzene hizalar: uyarlamalı eşikleme → köşe işaretleri → yön → homografi → boyut doğrulaması.
    /// Başarısızsa kullanıcıya yeniden çekim talimatı veren <see cref="OmrException"/> fırlatır.
    /// </summary>
    public static SheetRegistration Register(GrayImage image, SheetLayout layout)
    {
        var window = Math.Max(15, Math.Min(image.Width, image.Height) / 25) | 1;
        var dark = image.AdaptiveThreshold(window);

        var markers = MarkerDetector.Find(dark, image.Width, image.Height);
        var corners = markers.Select(m => (m.X, m.Y)).ToArray();
        var h = ResolveOrientation(layout, corners, dark, image.Width, image.Height);
        VerifyMarkerSizes(layout, h, markers);

        return new SheetRegistration { Image = image, H = h, Dark = dark };
    }

    /// <summary>4 olası köşe eşlemesinden yön işareti dolu, karşılıkları boş olanı seçer (0°/90°/180°/270°).</summary>
    private static Homography ResolveOrientation(SheetLayout layout, (double X, double Y)[] corners, bool[] dark, int width, int height)
    {
        Homography? best = null;
        var bestScore = double.MinValue;
        var radius = layout.OrientationMarkSize / 2.5;

        for (var k = 0; k < 4; k++)
        {
            var target = Enumerable.Range(0, 4).Select(i => corners[(i - k + 4) % 4]).ToArray();
            Homography h;
            try { h = Homography.FromPoints(layout.MarkerCenters, target); }
            catch (OmrException) { continue; }

            var mark = MeasureFill(h, dark, width, height, layout.OrientationMark, radius);
            var anti = layout.OrientationAntiMarks.Max(p => MeasureFill(h, dark, width, height, p, radius));
            var score = mark - anti;
            if (score > bestScore) { bestScore = score; best = h; }
        }

        if (best is null || bestScore < 0.4)
            throw new OmrException("Kâğıdın yönü belirlenemedi (sol üstteki yön işareti bulunamadı). Bu sistemin bastığı kâğıdı kullandığınızdan emin olun.");
        return best;
    }

    /// <summary>
    /// Bulunan her köşe lekesinin alanı, perspektife göre işaretin olması gereken alanıyla uyuşmalıdır.
    /// Köşelerden biri kadraj dışındaysa ve yerine başka bir leke seçildiyse bu kontrol yakalar.
    /// </summary>
    private static void VerifyMarkerSizes(SheetLayout layout, Homography h, (double X, double Y, int Area)[] markers)
    {
        var half = layout.MarkerSize / 2;
        foreach (var m in markers)
        {
            var center = layout.MarkerCenters.MinBy(c =>
            {
                var (x, y) = h.Map(c);
                return (x - m.X) * (x - m.X) + (y - m.Y) * (y - m.Y);
            });
            var quad = new[]
            {
                h.Map(center.X - half, center.Y - half), h.Map(center.X + half, center.Y - half),
                h.Map(center.X + half, center.Y + half), h.Map(center.X - half, center.Y + half)
            };
            double expected = 0;
            for (var i = 0; i < 4; i++)
                expected += quad[i].X * quad[(i + 1) % 4].Y - quad[(i + 1) % 4].X * quad[i].Y;
            expected = Math.Abs(expected) / 2;

            var ratio = m.Area / Math.Max(1, expected);
            if (ratio < 0.45 || ratio > 1.8)
                throw new OmrException("Köşe işaretlerinden biri görünmüyor veya kapalı. Kâğıdın dört köşesi de kadrajda olacak şekilde yeniden çekin.");
        }
    }

    /// <summary>Form koordinatlarında bir dairenin iç bölgesindeki (yarıçapın %60'ı) koyu piksel oranı.</summary>
    internal static double MeasureFill(Homography h, bool[] dark, int width, int height, PointMm center, double radius)
    {
        int hits = 0, total = 0;
        foreach (var (ox, oy) in SampleOffsets)
        {
            var (x, y) = h.Map(center.X + ox * radius, center.Y + oy * radius);
            var px = (int)Math.Round(x);
            var py = (int)Math.Round(y);
            if (px < 0 || py < 0 || px >= width || py >= height) continue;
            total++;
            if (dark[py * width + px]) hits++;
        }
        return total == 0 ? 0 : (double)hits / total;
    }

    internal static RectMm Inset(RectMm r, double mm) => new(r.X + mm, r.Y + mm, r.Width - 2 * mm, r.Height - 2 * mm);

    private static (double X, double Y)[] BuildSampleOffsets()
    {
        var list = new List<(double, double)>();
        for (var i = -4; i <= 4; i++)
            for (var j = -4; j <= 4; j++)
                if (i * i + j * j <= 16)
                    list.Add((i / 4.0 * 0.6, j / 4.0 * 0.6));
        return list.ToArray();
    }
}

namespace OptikSinav.Omr;

/// <summary>
/// Öğretmenin kendi sınav kâğıdına (A4 dikey PDF) basılan hizalama çerçevesi. Her şey kenar boşluklarındadır;
/// Word'ün varsayılan 2,5 cm kenar boşluğuyla hazırlanmış bir sınavın içeriğine dokunmaz.
///
///  • 4 köşede 6×6 mm dolu kare + sol üstte 3×3 mm yön işareti
///  • Sol kenar boşluğunda QR kod (sınav, kopya no, sayfa)
///  • Üst kenar boşluğunda kimlik satırı: "Ad Soyad ____  No ____" (öğrenci listesiyle basıldıysa ad ve numara yazılı)
/// </summary>
public static class FreeformLayout
{
    public const double PageWidth = 210;
    public const double PageHeight = 297;

    /// <summary>Kabul edilen sayfa boyutu toleransı (mm).</summary>
    public const double SizeTolerance = 3;

    public const double MarkerSize = 6;
    public static readonly PointMm[] MarkerCenters = [new(10, 10), new(200, 10), new(200, 287), new(10, 287)];

    public static readonly PointMm OrientationMark = new(19, 10);
    public const double OrientationMarkSize = 3;
    public static readonly PointMm[] OrientationAntiMarks = [new(191, 10), new(191, 287), new(19, 287)];

    public static readonly RectMm QrRect = new(7, 140, 13, 13);

    /// <summary>
    /// Üst kenar boşluğundaki kimlik satırı ve OCR için kırpılan yazı alanları. Yazı alanları, satırın üstündeki
    /// "Kopya · Sayfa" yazısının ALTINDAN başlar; aksi halde OCR o rakamları öğrenci numarası sanabilirdi.
    /// </summary>
    public static readonly RectMm IdentityStrip = new(24, 5, 162, 11);
    public static readonly RectMm NameWriteArea = new(43, 8.4, 78, 7.6);
    public static readonly RectMm NumberWriteArea = new(133, 8.4, 53, 7.6);

    /// <summary>"Kopya N · Sayfa x/y" yazısının taban çizgisi (kimlik satırının sağ üstü, yazı alanlarının üstünde).</summary>
    public const double CaptionBaselineY = 7.3;

    /// <summary>Karşılaştırma için sayfanın düzleştirilmiş görüntüsünün çözünürlüğü.</summary>
    public const int RasterPxPerMm = 5;
    public const int RasterWidth = (int)(PageWidth * RasterPxPerMm);
    public const int RasterHeight = (int)(PageHeight * RasterPxPerMm);

    public static bool IsA4Portrait(double widthMm, double heightMm) =>
        Math.Abs(widthMm - PageWidth) <= SizeTolerance && Math.Abs(heightMm - PageHeight) <= SizeTolerance;
}

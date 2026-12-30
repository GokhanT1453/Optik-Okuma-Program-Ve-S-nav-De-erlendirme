namespace OptikSinav.Omr;

/// <summary>Form koordinat sisteminde (milimetre, sol üst köşe orijin) bir nokta.</summary>
public readonly record struct PointMm(double X, double Y);

/// <summary>Form üzerinde dikdörtgen bölge (mm).</summary>
public readonly record struct RectMm(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>
/// Optik cevap formunun geometrisi (A4 dikey, mm). Form üretici (<see cref="FormRenderer"/>) ve okuyucu
/// (<see cref="OmrEngine"/>) AYNI ölçüleri kullandığı için okuma, kâğıdın fotoğraftaki konumundan bağımsızdır:
/// dört köşe işareti bulunur, perspektif düzeltilir ve her baloncuğun yeri buradan hesaplanır.
///
/// Yerleşim:
///  • 4 köşede 8×8 mm dolu kare (hizalama işaretleri) + sol üstte yön işareti (4×4 mm)
///  • Ad-soyad kutusu (el yazısı → OCR)
///  • Öğrenci numarası: 10 sütun yazma kutusu + 0-9 işaretleme ızgarası (OMR)
///  • Cevaplar: 3 blok × 20 satır = 60 soru, A-E
/// </summary>
public static class FormLayout
{
    public const double PageWidth = 210;
    public const double PageHeight = 297;

    // --- Hizalama işaretleri
    public const double MarkerSize = 8;
    public static readonly PointMm[] MarkerCenters =
    [
        new(14, 14),    // sol üst
        new(196, 14),   // sağ üst
        new(196, 283),  // sağ alt
        new(14, 283)    // sol alt
    ];

    /// <summary>Yön işareti yalnızca sol üst köşenin yanında bulunur; kâğıt ters/yan çekilse de yön bulunur.</summary>
    public static readonly PointMm OrientationMark = new(26, 14);
    public const double OrientationMarkSize = 4;

    /// <summary>Yön işaretinin diğer köşelerdeki "boş olması gereken" karşılıkları.</summary>
    public static readonly PointMm[] OrientationAntiMarks = [new(184, 14), new(184, 283), new(26, 283)];

    /// <summary>Sınava özel basılan formda QR kod (sınav kimliği). Kuralların altındaki boş alanda.</summary>
    public static readonly RectMm QrRect = new(168, 97, 20, 20);

    // --- Kimlik alanları
    public static readonly RectMm NameBox = new(20, 31, 170, 14);

    public const int NumberColumns = 10;
    public const double NumberColumnX0 = 22;
    public const double NumberColumnPitch = 7;
    public const double NumberRowY0 = 65;
    public const double NumberRowPitch = 5.5;
    public const double NumberBubbleRadius = 2.1;
    public static readonly RectMm NumberWriteBox = new(18.5, 53, NumberColumns * NumberColumnPitch, 7);

    public static PointMm NumberBubble(int column, int digit) =>
        new(NumberColumnX0 + column * NumberColumnPitch, NumberRowY0 + digit * NumberRowPitch);

    // --- Kitapçık türü (yalnızca birden çok kitapçıklı sınavın formunda basılır; kuralların altındaki boş alanda)
    public const int MaxBooklets = 4;
    public const double BookletBubbleRadius = 2.3;
    public static readonly RectMm BookletBox = new(98.5, 98, 40, 17);

    public static PointMm BookletBubble(int index) => new(104.5 + index * 9, 110);

    // --- Cevaplar
    public const int MaxQuestions = 60;
    public const int RowsPerBlock = 20;
    public const int MaxOptions = 5;
    public const double AnswerBlockX0 = 20;
    public const double AnswerBlockPitch = 62;
    public const double AnswerLabelToBubble = 10;
    public const double AnswerOptionPitch = 6.5;
    public const double AnswerRowY0 = 134;
    public const double AnswerRowPitch = 6.6;
    public const double AnswerBubbleRadius = 2.3;

    public static double AnswerLabelX(int questionIndex) =>
        AnswerBlockX0 + questionIndex / RowsPerBlock * AnswerBlockPitch;

    public static PointMm AnswerBubble(int questionIndex, int option)
    {
        var row = questionIndex % RowsPerBlock;
        return new(AnswerLabelX(questionIndex) + AnswerLabelToBubble + option * AnswerOptionPitch,
            AnswerRowY0 + row * AnswerRowPitch);
    }
}

namespace OptikSinav.Omr;

/// <summary>
/// Soruları ve optik bölümü aynı kâğıtta olan sınav kâğıdının ilk sayfasındaki üst kısım (A4 dikey, mm). Çizen
/// (<see cref="QuestionSheetRenderer"/>) ve okuyan (<see cref="QuestionSheetReader"/>) aynı ölçüleri kullanır.
///
///  • Dört köşede 6×6 mm kare ve sol üstte yön işareti: serbest sınav kâğıdının çerçevesiyle aynı (<see cref="FreeformLayout"/>)
///  • Başlık, sağında sınavı ve soru sayısını taşıyan QR kod
///  • Ad soyad, şube ve tarih satırı
///  • Öğrenci numarası: 10 sütun, yuvarlakların içinde rakam
///  • Cevaplar: üç sütun; soru başına yalnızca sorudaki kadar şık, yuvarlakların içinde harf
///
/// Yuvarlakların yeri yalnızca soru sayısına bağlıdır. 30 soruya kadar üst kısmın boyu aynıdır, sonra satır eklendikçe uzar.
/// </summary>
public sealed class QuestionSheetLayout
{
    public const int MaxQuestions = 60;
    public const int MaxOptions = 5;
    public const int NumberColumns = 10;

    public const double BubbleRadius = 2;
    public const double RowPitch = 4.9;
    public const double NumberPitch = 5.6;
    public const double OptionPitch = 5.8;
    private const int Blocks = 3;
    private const double BlockPitch = 40;

    public static readonly RectMm QrRect = new(179, 14, 14.25, 14.25);

    /// <summary>Elle yazılan numaranın kutuları.</summary>
    public static readonly RectMm NumberWriteBox = new(15.7, 42.5, NumberColumns * NumberPitch, 6);

    /// <summary>Ad soyad çizgisinin üstü (el yazısının görüntüsü buradan kırpılır).</summary>
    public static readonly RectMm NameArea = new(31, 23.5, 73, 10.5);

    public QuestionSheetLayout(int questionCount)
    {
        if (questionCount is < 1 or > MaxQuestions) throw new ArgumentOutOfRangeException(nameof(questionCount));
        QuestionCount = questionCount;
        Rows = Math.Max(10, (questionCount + Blocks - 1) / Blocks);
    }

    public int QuestionCount { get; }

    /// <summary>Bir cevap sütunundaki soru sayısı.</summary>
    public int Rows { get; }

    /// <summary>Son yuvarlak satırının altı.</summary>
    private double GridEnd => 50 + Rows * RowPitch;

    /// <summary>Yuvarlakları çevreleyen çerçeve.</summary>
    public RectMm Frame => new(13, 36, 184, GridEnd - 35);

    /// <summary>Soruların yazılabileceği ilk yükseklik.</summary>
    public double ContentTop => GridEnd + 6;

    public static PointMm NumberBubble(int column, int digit) => new(18.5 + column * NumberPitch, 52 + digit * RowPitch);

    /// <param name="question">0'dan başlayan soru sırası.</param>
    public PointMm AnswerBubble(int question, int option) =>
        new(BlockX(question) + 8 + option * OptionPitch, (Rows > 10 ? 47 : 52) + question % Rows * RowPitch);

    /// <summary>Soru numarasının sağ kenarı.</summary>
    public double NumberLabelRight(int question) => BlockX(question) + 3;

    private double BlockX(int question) => 80 + question / Rows * BlockPitch;
}

namespace OptikSinav.Omr;

/// <summary>Bir optik formun okunma sonucu.</summary>
public sealed class OmrReadResult
{
    /// <summary>
    /// Formdaki 60 sorunun tamamı (ortak OMR biçimi): A-E seçenek, '-' boş, '*' çoklu işaret, '?' belirsiz.
    /// Sınavın gerçek soru sayısı cevap anahtarından belirlenir; bkz. <see cref="KeyAnswers"/> ve <see cref="AnswersFor"/>.
    /// </summary>
    public required string Answers { get; init; }

    /// <summary>İşaretleme ızgarasından okunan öğrenci numarası; okunamayan haneler '?'. Hiç işaret yoksa null.</summary>
    public string? StudentNumber { get; init; }

    /// <summary>
    /// Kitapçık türü: A-D; işaretlenmemişse '-', iki tür işaretliyse '*', silikse '?'. Tek türlü sınavda (veya sorulmadıysa) null.
    /// </summary>
    public char? Booklet { get; init; }

    /// <summary>Okuma güveni (0-1): en belirsiz baloncuğun dolu/boş ayrımındaki netliği.</summary>
    public double Confidence { get; init; }

    /// <summary>Formun QR kodu (sınava özel basılmış formlarda). Genel/boş formda veya okunamazsa null.</summary>
    public SheetQr? Qr { get; init; }

    /// <summary>Ad-soyad kutusunun perspektifi düzeltilmiş görüntüsü (PNG). Cihazda OCR'a verilir, sunucuda kontrol için saklanır.</summary>
    public required byte[] NameImagePng { get; init; }

    /// <summary>Elle yazılmış numara kutularının görüntüsü (PNG).</summary>
    public required byte[] NumberImagePng { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>İşaretlenmiş son sorunun numarası. Cevap anahtarında soru sayısını belirler.</summary>
    public int AnsweredQuestionCount => Answers.TrimEnd('-').Length;

    /// <summary>Cevap anahtarı olarak okunduğunda: son işaretli soruya kadar olan cevaplar.</summary>
    public string KeyAnswers => Answers[..AnsweredQuestionCount];

    /// <summary>Öğrenci kâğıdı olarak okunduğunda: sınavın soru sayısı kadar cevap.</summary>
    public string AnswersFor(int questionCount) => Answers[..Math.Clamp(questionCount, 0, Answers.Length)];

    public int UnclearCount => Answers.Count(c => c == '?') + (StudentNumber?.Count(c => c == '?') ?? 0);

    /// <summary>Kitapçık türü okunamadıysa uyarı metni; okunduysa null.</summary>
    public static string? DescribeBooklet(char mark) => mark switch
    {
        '-' => "Kitapçık türü işaretlenmemiş.",
        '*' => "Birden fazla kitapçık türü işaretlenmiş.",
        '?' => "Kitapçık türündeki işaret belirsiz.",
        _ => null
    };

    /// <summary>QR kod başka bir sınavı gösteriyorsa uyarı metni; QR yoksa veya eşleşiyorsa null.</summary>
    public string? ExamMismatch(int examId) =>
        Qr is { Kind: SheetQr.OpticalForm or SheetQr.QuestionSheet } qr && qr.ExamId != examId
            ? $"Bu {(qr.Kind == SheetQr.OpticalForm ? "form" : "kâğıt")} başka bir sınav için basılmış (QR: sınav #{qr.ExamId}). Doğru sınavı seçtiğinizden emin olun."
            : null;
}

/// <summary>
/// Optik İşaret Tanıma (OMR) motoru. Saf C# ile yazılmıştır; aynı kod telefonda (MAUI) ve sunucuda çalışır.
///
/// İşlem hattı:
///  1. Gri tona çevirme ve küçültme
///  2. Hizalama (<see cref="SheetGeometry.Register"/>): eşikleme, köşe işaretleri, yön, homografi
///  3. QR kod (sınava özel form ise)
///  4. Her baloncukta doluluk oranı ölçümü ve sınıflandırma
///  5. Ad-soyad ve numara kutularının OCR için kırpılması
/// </summary>
public static class OmrEngine
{
    // Doluluk eşikleri: bkz. MarkClassifier (kayıtlı şablonlarla ortak)
    public const double FilledThreshold = MarkClassifier.FilledThreshold;
    public const double EmptyThreshold = MarkClassifier.EmptyThreshold;
    private const int MaxUnclearAnswers = 12;

    /// <param name="bookletCount">Sınavdaki kitapçık türü sayısı; 1 ise kitapçık alanına bakılmaz.</param>
    public static OmrReadResult Read(byte[] imageBytes, int optionCount = 5, int bookletCount = 1) =>
        Read(GrayImage.Decode(imageBytes), optionCount, bookletCount);

    public static OmrReadResult Read(GrayImage image, int optionCount = 5, int bookletCount = 1)
    {
        if (optionCount is < 2 or > FormLayout.MaxOptions)
            throw new ArgumentOutOfRangeException(nameof(optionCount));

        var sheet = SheetGeometry.Register(image, SheetLayouts.OpticalForm);
        var warnings = new List<string>();
        var margins = new List<double>();

        // --- Cevaplar
        var answers = new char[FormLayout.MaxQuestions];
        var fills = new double[optionCount];
        for (var q = 0; q < FormLayout.MaxQuestions; q++)
        {
            for (var o = 0; o < optionCount; o++)
                fills[o] = sheet.Fill(FormLayout.AnswerBubble(q, o), FormLayout.AnswerBubbleRadius);

            var (mark, margin) = Classify(fills);
            answers[q] = mark >= 0 ? (char)('A' + mark) : (char)(-mark);
            margins.Add(margin);
        }

        // --- Öğrenci numarası (sütun başına 0-9)
        var digits = new char?[FormLayout.NumberColumns];
        var digitFills = new double[10];
        for (var col = 0; col < FormLayout.NumberColumns; col++)
        {
            for (var d = 0; d < 10; d++)
                digitFills[d] = sheet.Fill(FormLayout.NumberBubble(col, d), FormLayout.NumberBubbleRadius);

            var (mark, margin) = Classify(digitFills);
            digits[col] = mark >= 0 ? (char)('0' + mark) : mark == -'-' ? null : '?';
            if (mark != -'-') margins.Add(margin);
        }

        var studentNumber = BuildNumber(digits);
        if (studentNumber is null) warnings.Add("Öğrenci numarası işaretlenmemiş.");
        else if (studentNumber.Contains('?')) warnings.Add("Öğrenci numarasının bazı haneleri okunamadı.");

        // --- Kitapçık türü
        char? booklet = null;
        if (bookletCount > 1)
        {
            var bookletFills = Enumerable.Range(0, Math.Min(bookletCount, FormLayout.MaxBooklets))
                .Select(i => sheet.Fill(FormLayout.BookletBubble(i), FormLayout.BookletBubbleRadius)).ToArray();
            var (mark, margin) = Classify(bookletFills);
            booklet = mark >= 0 ? (char)('A' + mark) : (char)(-mark);
            if (mark != -'-') margins.Add(margin);
            if (OmrReadResult.DescribeBooklet(booklet.Value) is { } problem) warnings.Add(problem);
        }

        var unclear = answers.Count(c => c == '?');

        // Hizalama yanlışsa baloncuklar boşluğa/yazıya denk gelir ve çok sayıda "belirsiz" üretir.
        // Gerçek bir kâğıtta bu kadar belirsiz işaret beklenmez: tahmin etmek yerine yeniden çekim istenir.
        if (unclear > MaxUnclearAnswers)
            throw new OmrException("Form doğru hizalanamadı. Kâğıdın tamamı ve dört köşedeki siyah kareler görünecek şekilde, düz ve iyi ışıkta yeniden çekin.");

        if (unclear > 0) warnings.Add($"{unclear} soruda belirsiz işaret.");

        return new OmrReadResult
        {
            Answers = new string(answers),
            StudentNumber = studentNumber,
            Booklet = booklet,
            Confidence = Math.Round(margins.Count == 0 ? 0 : Math.Clamp(margins.Min(), 0, 1), 3),
            Qr = sheet.ReadQr(FormLayout.QrRect),
            // 1 mm içeriden kırpılır: kutunun basılı çerçevesi OCR'da "|" gibi sahte karakter üretmesin.
            NameImagePng = sheet.CropPng(SheetGeometry.Inset(FormLayout.NameBox, 1)),
            NumberImagePng = sheet.CropPng(FormLayout.NumberWriteBox),
            Warnings = warnings
        };
    }

    private static (int Mark, double Margin) Classify(double[] fills) => MarkClassifier.Classify(fills);

    private static string? BuildNumber(char?[] digits) => MarkClassifier.BuildNumber(digits);
}

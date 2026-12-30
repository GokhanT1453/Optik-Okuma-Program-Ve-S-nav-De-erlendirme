using System.Globalization;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace OptikSinav.Omr;

/// <summary>
/// Kâğıt üzerindeki QR kodun içeriği.
/// <list type="bullet">
/// <item>Optik form: <c>OSF1:{sınavId}</c></item>
/// <item>Serbest sınav kâğıdı: <c>OSK1:{sınavId}:{kopyaNo}:{sayfa}:{sayfaSayısı}</c></item>
/// <item>Soruları ve optik bölümü aynı olan kâğıt: <c>OSW1:{sınavId}:{soruSayısı}:{soruların hali}</c></item>
/// </list>
/// Kopya numarası, çok sayfalı bir kâğıdın sayfalarını birbirine bağlar; öğrenci listesiyle basıldıysa öğrenciyi de belirler.
/// </summary>
public sealed record SheetQr(string Kind, int ExamId, int CopyNo = 0, int Page = 1, int PageCount = 1)
{
    public const string OpticalForm = "OSF1";
    public const string FreeformPage = "OSK1";
    public const string QuestionSheet = "OSW1";

    /// <summary>Kâğıttaki soru sayısı (yalnızca <see cref="QuestionSheet"/>): yuvarlakların yeri buna bağlıdır.</summary>
    public int QuestionCount { get; init; }

    /// <summary>Kâğıt basıldığında soruların hali (yalnızca <see cref="QuestionSheet"/>).</summary>
    public string Revision { get; init; } = "";

    public static SheetQr ForQuestionSheet(int examId, int questionCount, string revision) =>
        new(QuestionSheet, examId) { QuestionCount = questionCount, Revision = revision };

    public string Encode() => Kind switch
    {
        OpticalForm => $"{OpticalForm}:{ExamId}",
        QuestionSheet => $"{QuestionSheet}:{ExamId}:{QuestionCount}:{Revision}",
        _ => $"{FreeformPage}:{ExamId}:{CopyNo}:{Page}:{PageCount}"
    };

    public static SheetQr? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split(':');
        int Int(int i) => int.Parse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture);
        try
        {
            return parts[0] switch
            {
                OpticalForm when parts.Length == 2 => new SheetQr(OpticalForm, Int(1)),
                FreeformPage when parts.Length == 5 => new SheetQr(FreeformPage, Int(1), Int(2), Int(3), Int(4)),
                QuestionSheet when parts.Length == 4 && Int(2) is >= 1 and <= QuestionSheetLayout.MaxQuestions => ForQuestionSheet(Int(1), Int(2), parts[3]),
                _ => null
            };
        }
        catch (System.FormatException) { return null; }
        catch (OverflowException) { return null; }
    }
}

/// <summary>QR kod üretimi (baskı için modül matrisi) ve okunması (ZXing.Net, saf C#).</summary>
public static class QrCodes
{
    /// <summary>QR modül matrisi; true = siyah modül. Kenar boşluğu (quiet zone) dahil değildir.</summary>
    public static bool[,] Encode(string text)
    {
        var matrix = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0,
            new Dictionary<EncodeHintType, object>
            {
                [EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.M,
                [EncodeHintType.MARGIN] = 0
            });

        var result = new bool[matrix.Width, matrix.Height];
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
                result[x, y] = matrix[x, y];
        return result;
    }

    /// <summary>Gri tonlamalı (perspektifi düzeltilmiş) bir görüntüden QR okur; bulunamazsa null.</summary>
    public static string? Decode(byte[] gray, int width, int height)
    {
        var source = new RGBLuminanceSource(gray, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
        var hints = new Dictionary<DecodeHintType, object>
        {
            [DecodeHintType.TRY_HARDER] = true,
            [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { BarcodeFormat.QR_CODE }
        };

        foreach (var binarizer in new Binarizer[] { new HybridBinarizer(source), new GlobalHistogramBinarizer(source) })
        {
            try
            {
                var result = new QRCodeReader().decode(new BinaryBitmap(binarizer), hints);
                if (result?.Text is { Length: > 0 } text) return text;
            }
            catch (ReaderException) { }
        }
        return null;
    }
}

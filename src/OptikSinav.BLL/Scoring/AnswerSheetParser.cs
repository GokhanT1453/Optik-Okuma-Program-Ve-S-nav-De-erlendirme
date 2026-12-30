using OptikSinav.Entities;
namespace OptikSinav.BLL.Scoring;

public enum MarkKind
{
    /// <summary>Tek bir seçenek işaretlenmiş.</summary>
    Option,
    /// <summary>Hiçbir seçenek işaretlenmemiş.</summary>
    Blank,
    /// <summary>Birden fazla seçenek işaretlenmiş.</summary>
    Multiple,
    /// <summary>OMR işareti güvenle tespit edemedi; kullanıcı kontrolü gerekir.</summary>
    Unclear
}

/// <summary>Bir sorunun okunan işareti.</summary>
public readonly record struct AnswerMark(MarkKind Kind, char? Option = null)
{
    public static AnswerMark Blank => new(MarkKind.Blank);
    public static AnswerMark Multiple => new(MarkKind.Multiple);
    public static AnswerMark Unclear => new(MarkKind.Unclear);
    public static AnswerMark Of(char option) => new(MarkKind.Option, option);

    public char ToChar() => Kind switch
    {
        MarkKind.Option => Option!.Value,
        MarkKind.Blank => AnswerSheetParser.BlankChar,
        MarkKind.Multiple => AnswerSheetParser.MultipleChar,
        _ => AnswerSheetParser.UnclearChar
    };
}

public sealed class AnswerParseResult
{
    public bool Success => Error is null;
    public string? Error { get; init; }
    public IReadOnlyList<AnswerMark> Marks { get; init; } = [];

    public int UnclearCount => Marks.Count(m => m.Kind == MarkKind.Unclear);
    public int BlankCount => Marks.Count(m => m.Kind == MarkKind.Blank);
    public int MultipleCount => Marks.Count(m => m.Kind == MarkKind.Multiple);

    /// <summary>Normalize edilmiş biçim, ör. "AB-*C?".</summary>
    public string Normalized => AnswerSheetParser.Format(Marks);

    public static AnswerParseResult Fail(string error) => new() { Error = error };
}

/// <summary>
/// OMR çıktısının ortak metin biçimini çözümler. Mobil kamera okuyucusu ve manuel giriş aynı biçimi üretir:
/// her karakter bir soru — A..E seçenek, '-' (veya '_', '.') boş, '*' çoklu işaret, '?' belirsiz.
/// Boşluklar yok sayılır, böylece "ABCDE ABCDE" gibi gruplanmış giriş de kabul edilir.
/// </summary>
public static class AnswerSheetParser
{
    public const char BlankChar = '-';
    public const char MultipleChar = '*';
    public const char UnclearChar = '?';
    public const int MaxQuestions = 200;

    public static AnswerParseResult Parse(string? raw, int optionCount)
    {
        if (optionCount is < 2 or > 5)
            return AnswerParseResult.Fail("Seçenek sayısı 2 ile 5 arasında olmalıdır.");

        var marks = new List<AnswerMark>();
        var lastOption = (char)('A' + optionCount - 1);

        foreach (var c in raw ?? string.Empty)
        {
            if (char.IsWhiteSpace(c)) continue;

            // ToUpperInvariant: Türkçe kültürde 'i' → 'İ' dönüşümünden etkilenmemek için.
            var u = char.ToUpperInvariant(c);
            if (u >= 'A' && u <= lastOption) marks.Add(AnswerMark.Of(u));
            else if (u is BlankChar or '_' or '.') marks.Add(AnswerMark.Blank);
            else if (u == MultipleChar) marks.Add(AnswerMark.Multiple);
            else if (u == UnclearChar) marks.Add(AnswerMark.Unclear);
            else if (u >= 'A' && u <= 'Z')
                return AnswerParseResult.Fail($"{marks.Count + 1}. soruda geçersiz seçenek '{c}'. Bu sınavda seçenekler A-{lastOption} arasındadır.");
            else
                return AnswerParseResult.Fail($"{marks.Count + 1}. soruda tanınmayan karakter '{c}'.");
        }

        if (marks.Count == 0)
            return AnswerParseResult.Fail("Hiç cevap okunamadı.");
        if (marks.Count > MaxQuestions)
            return AnswerParseResult.Fail($"En fazla {MaxQuestions} soru desteklenir.");

        return new AnswerParseResult { Marks = marks };
    }

    public static string Format(IEnumerable<AnswerMark> marks) => string.Concat(marks.Select(m => m.ToChar()));
}

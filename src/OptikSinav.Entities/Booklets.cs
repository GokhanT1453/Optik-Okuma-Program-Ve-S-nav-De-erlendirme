using OptikSinav.Entities;

namespace OptikSinav.Entities;

/// <summary>
/// Kitapçık türleri (soru grubu): aynı soruların farklı sırayla basıldığı A, B, C, D kitapçıkları.
/// Tek türlü sınavda bütün sorular ve anahtar "A" altında tutulur; kullanıcıya kitapçıktan söz edilmez.
/// </summary>
public static class Booklets
{
    public const int Max = 4;
    public const char First = 'A';

    public static IReadOnlyList<char> Letters(int count) => "ABCD"[..Math.Clamp(count, 1, Max)].ToCharArray();

    /// <summary>Ekrandan veya uygulamadan gelen tür; sınavda yoksa null.</summary>
    public static char? Parse(string? value, int count)
    {
        var letter = value?.Trim() is { Length: 1 } v ? char.ToUpperInvariant(v[0]) : '\0';
        return count > 1 && Letters(count).Contains(letter) ? letter : null;
    }

    /// <summary>"A-D"; iletilerde geçerli türleri göstermek için.</summary>
    public static string Range(int count) => $"A-{Letters(count)[^1]}";
}

/// <summary>
/// Kitapçıkların soru sırası: B, C ve D kitapçığındaki her sorunun A kitapçığındaki numarası. İsteğe bağlıdır; puanlamada
/// kullanılmaz. Girilirse konu analizi ve soru başarısı bütün kitapçıklar için birlikte hesaplanır.
/// Saklama biçimi: "B=5,12,1;C=2,1,3" (B kitapçığının 1. sorusu, A kitapçığının 5. sorusudur).
/// </summary>
public sealed class BookletOrder
{
    private readonly Dictionary<char, int[]> _orders = [];
    private readonly int _bookletCount;

    private BookletOrder(int bookletCount) => _bookletCount = bookletCount;

    public static BookletOrder Of(Exam exam)
    {
        var result = new BookletOrder(exam.BookletCount);
        foreach (var part in (exam.BookletOrder ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            // Anahtar yeniden okutulup soru sayısı değiştiyse eski sıra geçersizdir; bilinmiyor sayılır.
            if (part.Length > 2 && Parse(part[2..], exam.QuestionCount ?? 0, out _) is { } order) result._orders[part[0]] = order;
        }
        return result;
    }

    /// <summary>Bütün kitapçıkların sırası biliniyor mu? Tek türlü sınavda her zaman true.</summary>
    public bool IsComplete => Booklets.Letters(_bookletCount).All(IsKnown);

    public bool IsKnown(char booklet) => booklet == Booklets.First || _orders.ContainsKey(booklet);

    public IReadOnlyList<int>? Get(char booklet) => _orders.GetValueOrDefault(booklet);

    /// <summary>Sorunun A kitapçığındaki numarası; sıra girilmediyse null.</summary>
    public int? ToFirst(char? booklet, int number) =>
        _bookletCount <= 1 || booklet == Booklets.First ? number
        : booklet is { } b && _orders.TryGetValue(b, out var order) && number >= 1 && number <= order.Length ? order[number - 1]
        : null;

    /// <summary>"5 12 1 …" biçimindeki listeyi çözer: her A numarası tam bir kez geçmelidir.</summary>
    public static int[]? Parse(string? text, int questionCount, out string? error)
    {
        error = null;
        var parts = (text ?? "").Split([' ', ',', ';', '\t', '\r', '\n', '-'], StringSplitOptions.RemoveEmptyEntries);
        var order = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out order[i]) || order[i] < 1 || order[i] > questionCount)
            {
                error = $"\"{parts[i]}\" geçerli bir soru numarası değil (1-{questionCount} arasında olmalı).";
                return null;
            }
        if (order.Length != questionCount)
        {
            error = $"{questionCount} numara yazılmalı; {order.Length} numara var.";
            return null;
        }
        if (order.GroupBy(n => n).FirstOrDefault(g => g.Count() > 1) is { } repeated)
        {
            error = $"{repeated.Key} numarası birden fazla yazılmış; her soru bir kez geçmeli.";
            return null;
        }
        return order;
    }

    public static string? Serialize(IReadOnlyDictionary<char, int[]> orders) =>
        orders.Count == 0 ? null : string.Join(';', orders.OrderBy(o => o.Key).Select(o => $"{o.Key}={string.Join(',', o.Value)}"));
}
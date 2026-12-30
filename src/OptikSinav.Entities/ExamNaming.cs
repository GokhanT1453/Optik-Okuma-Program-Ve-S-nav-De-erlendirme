using System.Globalization;

namespace OptikSinav.Entities;

/// <summary>
/// Sınav adını seçimlerden oluşturur; kullanıcı adı elle yazmaz. Örnek:
/// "Manisa Celal Bayar Üniversitesi, Bilgisayar Programcılığı Bölümü, Matematik Dersi Vize Sınavı".
/// </summary>
public static class ExamNaming
{
    public const int MaxLength = 400;
    public const int MaxNoteLength = 60;

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>Bu eklerden biriyle biten bölüm adına ayrıca "Bölümü" eklenmez.</summary>
    private static readonly string[] UnitSuffixes =
        ["bölümü", "programı", "anabilim dalı", "bilim dalı", "fakültesi", "yüksekokulu", "enstitüsü", "konservatuvarı"];

    public static string TypeLabel(ExamType type) => type switch
    {
        ExamType.AraSinav => "Vize Sınavı",
        ExamType.Final => "Final Sınavı",
        ExamType.Butunleme => "Bütünleme Sınavı",
        ExamType.Quiz => "Kısa Sınavı",
        ExamType.Mazeret => "Mazeret Sınavı",
        ExamType.TekDers => "Tek Ders Sınavı",
        ExamType.Muafiyet => "Muafiyet Sınavı",
        _ => "Sınavı"
    };

    /// <param name="sequence">Aynı türden birden çok sınav varsa kaçıncısı olduğu ("2. Vize Sınavı"); yoksa null.</param>
    /// <param name="note">İsteğe bağlı ayırt edici ek ("1. Öğretim"); adın sonuna parantez içinde eklenir.</param>
    public static string Compose(string? university, string? department, string? courseName, ExamType type,
        int? sequence = null, string? note = null)
    {
        var last = $"{WithSuffix(Clean(courseName), "Dersi", "dersi")} {(sequence is > 0 ? $"{sequence}. " : "")}{TypeLabel(type)}".Trim();
        var parts = new[] { Clean(university), WithSuffix(Clean(department), "Bölümü", UnitSuffixes), last };
        var title = string.Join(", ", parts.Where(p => p.Length > 0));
        if (Clean(note) is { Length: > 0 } extra) title += $" ({extra})";
        return title.Length > MaxLength ? title[..MaxLength] : title;
    }

    /// <summary>Baştaki/sondaki ve art arda gelen boşlukları temizler.</summary>
    public static string Clean(string? value) =>
        string.Join(' ', (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>İki adın büyük/küçük harf ve boşluk farkı dışında aynı olup olmadığı (Türkçe i/ı kuralıyla).</summary>
    public static bool SameName(string? a, string? b) =>
        string.Equals(Clean(a).ToLower(Turkish), Clean(b).ToLower(Turkish), StringComparison.Ordinal);

    private static string WithSuffix(string value, string suffix, params string[] present)
    {
        if (value.Length == 0) return value;
        var lower = value.ToLower(Turkish);
        return present.Any(p => lower.EndsWith(p, StringComparison.Ordinal)) ? value : $"{value} {suffix}";
    }
}

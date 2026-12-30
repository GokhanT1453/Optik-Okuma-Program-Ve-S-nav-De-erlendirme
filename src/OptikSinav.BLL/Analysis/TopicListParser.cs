using OptikSinav.Entities;
using System.Globalization;
using System.Text.RegularExpressions;
using OptikSinav.Helpers;

namespace OptikSinav.BLL.Analysis;

/// <summary>Yüklenen konu ve (yazıldıysa) o konuya ait soru numaraları.</summary>
public sealed record TopicLine(string Name, IReadOnlyList<int> Questions);

/// <summary>
/// Kullanıcının yapıştırdığı veya dosyadan yüklediği konu listesini çözümler. Kabul edilen satırlar:
/// "Türev", "3. Türev" (numaralı listede sıra numarası atılır), "Türev: 1-10, 15", "1-10: Türev" ve iki sütunlu
/// tablo (Soru | Konu).
/// Aynı konu birden çok satırda geçerse soruları birleştirilir.
/// </summary>
public static partial class TopicListParser
{
    public const int MaxNameLength = 150;
    public const int MaxTopics = 200;

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>"1-10, 15 18" biçimindeki soru listesi.</summary>
    private const string Spec = @"\d{1,3}(?:\s*[-–]\s*\d{1,3})?(?:\s*[,\s]\s*\d{1,3}(?:\s*[-–]\s*\d{1,3})?)*";

    [GeneratedRegex(@"^\s*" + Spec + @"\s*[.,]?\s*$")] private static partial Regex OnlyQuestions();
    [GeneratedRegex(@"^\s*(?<q>" + Spec + @")\s*:\s*(?<n>\S.*)$")] private static partial Regex QuestionsFirst();
    [GeneratedRegex(@"^(?<n>.*?\S)\s*:\s*(?<q>" + Spec + @")\s*$")] private static partial Regex NameFirst();
    [GeneratedRegex(@"^\s*[•*\-–]\s+")] private static partial Regex Bullet();
    [GeneratedRegex(@"^\s*(?<no>\d{1,3})\s*[.)\-–]\s*(?!hafta|ünite|bölüm|kısım)(?=[^\d\s])")] private static partial Regex Numbering();
    [GeneratedRegex(@"(?<a>\d{1,3})(?:\s*[-–]\s*(?<b>\d{1,3}))?")] private static partial Regex Range();

    /// <summary>Düz metni satır ve sütunlara böler (sekme veya noktalı virgül sütun ayırır; Excel'den yapıştırma da böyledir).</summary>
    public static IReadOnlyList<IReadOnlyList<string>> SplitText(string? text) =>
        (text ?? "").Split('\n').Select(l => (IReadOnlyList<string>)l.TrimEnd('\r').Split('\t', ';')).ToList();

    public static IReadOnlyList<TopicLine> Parse(IEnumerable<IReadOnlyList<string>> rows)
    {
        var entries = new List<(string Name, string Spec)>();
        int topicColumn = -1, questionColumn = -1;
        var first = true;

        foreach (var raw in rows)
        {
            var cells = raw.Select(c => ExamNaming.Clean(c.Trim('"', '\uFEFF', ' ', '\t'))).ToList();
            if (cells.All(c => c.Length == 0)) continue;
            if (first)
            {
                first = false;
                var heads = cells.Select(c => c.ToLower(Turkish)).ToList();
                if (heads.Any(h => h is "konu" or "konular" or "konu adı" or "konu başlığı"))
                {
                    topicColumn = heads.FindIndex(h => h.StartsWith("konu", StringComparison.Ordinal));
                    questionColumn = heads.FindIndex(h => h.StartsWith("soru", StringComparison.Ordinal));
                    continue;
                }
            }

            var (name, spec) = topicColumn >= 0
                ? (Cell(cells, topicColumn), Cell(cells, questionColumn))
                : Interpret(cells.Where(c => c.Length > 0).ToList());
            if (topicColumn >= 0 && spec.Length == 0) (name, spec) = Interpret([name]);
            name = Bullet().Replace(name, "").Trim();
            if (name.Length == 0 || OnlyQuestions().IsMatch(name)) continue;
            entries.Add((name, spec));
        }

        var names = StripNumbering(entries.Select(e => e.Name).ToList());
        var order = new List<string>();
        var questions = new Dictionary<string, SortedSet<int>>();
        for (var i = 0; i < entries.Count; i++)
        {
            var name = names[i];
            if (name.Length > MaxNameLength) name = name[..MaxNameLength].TrimEnd();

            var known = order.Find(n => ExamNaming.SameName(n, name));
            if (known is null)
            {
                if (order.Count == MaxTopics) break;
                order.Add(known = name);
                questions[known] = [];
            }
            questions[known].UnionWith(ParseQuestions(entries[i].Spec));
        }
        return order.Select(n => new TopicLine(n, questions[n].ToList())).ToList();
    }

    /// <summary>
    /// Sıra numaraları yalnızca liste baştan sona ardışık numaralıysa atılır; "2. Dünya Savaşı" gibi adı sayıyla başlayan
    /// bir konu bozulmasın.
    /// </summary>
    private static List<string> StripNumbering(List<string> names)
    {
        var matches = names.Select(n => Numbering().Match(n.ToLower(Turkish))).ToList();
        if (matches.Count == 0 || matches.Any(m => !m.Success)) return names;

        var numbers = matches.Select(m => int.Parse(m.Groups["no"].Value)).ToList();
        if (numbers[0] != 1 || numbers.Where((n, i) => n != i + 1).Any()) return names;

        var stripped = names.Select((n, i) => n[matches[i].Length..].Trim()).ToList();
        return stripped.Distinct().Count() == names.Count ? stripped : names;
    }

    /// <summary>"1-10, 15" → 1..10 ve 15. Ters yazılan aralık (10-1) da kabul edilir.</summary>
    public static IReadOnlyList<int> ParseQuestions(string? spec)
    {
        var result = new SortedSet<int>();
        foreach (Match m in Range().Matches(spec ?? ""))
        {
            var a = int.Parse(m.Groups["a"].Value);
            var b = m.Groups["b"].Success ? int.Parse(m.Groups["b"].Value) : a;
            for (var q = Math.Min(a, b); q <= Math.Max(a, b); q++) if (q > 0) result.Add(q);
        }
        return result.ToList();
    }

    private static string Cell(List<string> cells, int index) => index >= 0 && index < cells.Count ? cells[index] : "";

    private static (string Name, string Spec) Interpret(List<string> cells)
    {
        if (cells.Count == 0) return ("", "");
        if (cells.Count == 1)
        {
            var m = QuestionsFirst().Match(cells[0]);
            if (!m.Success) m = NameFirst().Match(cells[0]);
            return m.Success ? (m.Groups["n"].Value, m.Groups["q"].Value) : (cells[0], "");
        }
        // Çok sütunlu satır: sayı/aralık sütunu sorular, en uzun metin konu adıdır (ör. "1. Hafta | Limit ve Süreklilik").
        var spec = cells.FirstOrDefault(c => OnlyQuestions().IsMatch(c)) ?? "";
        var name = cells.Where(c => !OnlyQuestions().IsMatch(c)).OrderByDescending(c => c.Length).FirstOrDefault() ?? "";
        return (name, spec);
    }
}

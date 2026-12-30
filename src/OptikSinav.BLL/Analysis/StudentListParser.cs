using OptikSinav.Entities;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OptikSinav.Helpers;
using OptikSinav.BLL.Scoring;

namespace OptikSinav.BLL.Analysis;

/// <summary>Listeden okunan bir öğrenci. Row: dosyadaki satır numarası (1'den başlar).</summary>
public sealed record StudentLine(int Row, string Number, string FullName, string? Section);

/// <summary>Alınamayan satır ve nedeni.</summary>
public sealed record SkippedLine(int Row, string Reason);

public sealed record StudentList(IReadOnlyList<StudentLine> Students, IReadOnlyList<SkippedLine> Skipped);

/// <summary>
/// Öğrenci listesini (Excel, CSV) çözümler. Sütunlar başlıklarından bulunur: "Öğrenci No", "Adı Soyadı" veya ayrı
/// "Adı" ve "Soyadı", "Şube". Başlığın üstünde okul veya ders adı yazan satırlar olabilir. Başlık yoksa sütunlar
/// içindeki yazılara bakılarak ayırt edilir.
/// </summary>
public static partial class StudentListParser
{
    public const int MaxNumberLength = 20, MaxNameLength = 100;
    private const int HeaderSearchRows = 30;
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private const string Who = "(?:ogrenci(?:nin)?|ogr)? ?";
    [GeneratedRegex("^(?:ogrenci(?:nin)?|ogr|okul|universite) ?(?:no|nu|num|numara|numarasi)$|^numara(?:si)?$")] private static partial Regex NumberHead();
    [GeneratedRegex("^" + Who + "(?:adi?|isi?mi?) ?(?:ve )?(?:soy ?adi?|soy ?isi?mi?)$|^ogrenci$")] private static partial Regex FullNameHead();
    [GeneratedRegex("^" + Who + "(?:adi?|isi?mi?)$")] private static partial Regex FirstNameHead();
    [GeneratedRegex("^" + Who + "(?:soy ?adi?|soy ?isi?mi?)$")] private static partial Regex LastNameHead();
    [GeneratedRegex("^(?:sinif ?)?sube(?:si)?(?: ?(?:no|adi|kodu))?$|^(?:ders )?grubu?$|^grup$")] private static partial Regex SectionHead();

    /// <summary>
    /// Düz metni satır ve sütunlara böler. Excel'den yapıştırılan yazıda sütunları sekme, Excel'in Türkçe CSV kaydında
    /// noktalı virgül ayırır; ikisi de yoksa virgüle bakılır.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> SplitText(string? text)
    {
        var lines = (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var separator = new[] { '\t', ';', ',' }.FirstOrDefault(s => lines.Any(l => l.Contains(s)), '\t');
        return lines.Select(l => (IReadOnlyList<string>)l.Split(separator)).ToList();
    }

    /// <summary>Sütunların yeri; -1: yok. Last doluysa ad ve soyad ayrı sütundadır.</summary>
    private readonly record struct Columns(int Number, int Name, int Last, int Section);

    /// <returns>Numara ve ad sütunu bulunamadıysa null.</returns>
    public static StudentList? Parse(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var table = rows.Select(r => r.Select(c => ExamNaming.Clean(c.Trim('"', '\uFEFF', '\u00A0', ' ', '\t'))).ToArray()).ToList();
        var start = 0;
        Columns? found = null;
        for (var i = 0; i < Math.Min(HeaderSearchRows, table.Count) && found is null; i++)
        {
            found = FromHeads(table, i);
            start = i + 1;
        }
        if (found is null) (found, start) = (FromContent(table), 0);
        if (found is not { } columns) return null;

        var students = new List<StudentLine>();
        var skipped = new List<SkippedLine>();
        var known = new Dictionary<string, StudentLine>();
        for (var i = start; i < table.Count; i++)
        {
            string Cell(int column) => column >= 0 && column < table[i].Length ? table[i][column] : "";
            var number = Digits(Cell(columns.Number));
            var name = ExamNaming.Clean($"{Cell(columns.Name)} {Cell(columns.Last)}");
            var section = Cell(columns.Section);

            // Boş satırlar, sayfa sonu notları ("Toplam | 42") ve her sayfada yinelenen başlık öğrenci değildir.
            var hasNumber = number.Length > 0 && number.All(char.IsAsciiDigit);
            if (!name.Any(char.IsLetter) && !hasNumber || FromHeads(table, i) is not null) continue;
            var problem = Problem(number, name, section);
            if (problem is null && known.TryGetValue(number, out var first))
            {
                if (ExamNaming.SameName(first.FullName, name)) continue;
                problem = $"{number} numarası {first.Row}. satırda {first.FullName} için de yazılmış";
            }
            if (problem is not null) { skipped.Add(new SkippedLine(i + 1, problem)); continue; }

            students.Add(known[number] = new StudentLine(i + 1, number, name, section.Length == 0 ? null : section));
        }
        return new StudentList(students, skipped);
    }

    /// <summary>Elle ve dosyadan ekleme aynı kurallardan geçer. Sorun yoksa null.</summary>
    public static string? Problem(string number, string name, string? section) =>
        number.Length == 0 ? $"{name}: numarası yok"
        : !StudentIdentityCheck.IsNumberReadable(number) || number.Any(c => !char.IsAsciiDigit(c)) ? $"\"{number}\" bir öğrenci numarası değil; yalnızca rakam olmalı"
        : number.Length > MaxNumberLength ? $"Öğrenci numarası en fazla {MaxNumberLength} rakam olabilir"
        : !StudentIdentityCheck.IsNameReadable(name) || !name.Any(char.IsLetter) ? $"{number}: ad soyad yok veya hatalı"
        : name.Length > MaxNameLength ? $"{number}: ad soyad en fazla {MaxNameLength} karakter olabilir"
        : section?.Length > CourseStudent.MaxSectionLength ? $"{number}: şube en fazla {CourseStudent.MaxSectionLength} karakter olabilir"
        : null;

    /// <summary>"2023 1234" ve "2023-1234" gibi bölünmüş numaralar birleştirilir.</summary>
    public static string Digits(string? number) => (number ?? "").Trim() is var n && n.All(c => char.IsAsciiDigit(c) || c is ' ' or '-' or '.' or '\u00A0')
        ? string.Concat(n.Where(char.IsAsciiDigit))
        : n;

    // ------------------------------------------------------------------ Sütunları bulma

    private static Columns? FromHeads(List<string[]> table, int row)
    {
        var heads = table[row].Select(Fold).ToArray();
        int Find(Regex head) => Array.FindIndex(heads, h => head.IsMatch(h));

        // Yalnızca "No" yazan sütun çoğu listede sıra numarasıdır (1, 2, 3…); daha açık bir başlık yoksa ve sırayla
        // gitmiyorsa öğrenci numarası sayılır.
        var number = Find(NumberHead());
        if (number < 0)
        {
            number = Array.FindIndex(heads, h => h is "no" or "nu");
            if (number >= 0 && IsOrder(table.Skip(row + 1).Where(r => number < r.Length && r[number].Length > 0).Select(r => r[number]))) return null;
        }
        int full = Find(FullNameHead()), first = Find(FirstNameHead()), last = Find(LastNameHead());
        var name = full >= 0 && (first < 0 || last < 0) ? full : first;
        if (number < 0 || name < 0) return null;

        var section = Find(SectionHead());
        if (section < 0)
        {
            // Üniversitede "Sınıf" öğretim yılıdır (1, 2…); "9-A" gibi harf içeriyorsa şubedir.
            var grade = Array.FindIndex(heads, h => h is "sinif" or "sinifi");
            if (grade >= 0 && table.Skip(row + 1).Any(r => grade < r.Length && r[grade].Any(char.IsLetter))) section = grade;
        }
        return new Columns(number, name, name == full ? -1 : last, section);
    }

    private static Columns? FromContent(List<string[]> table)
    {
        var rows = table.Where(r => r.Any(c => c.Length > 0)).ToList();
        if (rows.Count == 0) return null;
        var width = rows.Max(r => r.Length);
        List<string> Column(int c) => rows.Select(r => c < r.Length ? r[c] : "").Where(v => v.Length > 0).ToList();
        bool Mostly(List<string> values, Func<string, bool> is_) => values.Count > 0 && values.Count(is_) * 10 >= values.Count * 7;

        // Öğrenci numarası: en uzun rakam sütunu.
        var number = Enumerable.Range(0, width).Select(c => (Index: c, Values: Column(c)))
            .Where(c => Mostly(c.Values, v => Digits(v) is { Length: > 0 } d && d.All(char.IsAsciiDigit)) && !IsOrder(c.Values))
            .OrderByDescending(c => c.Values.Average(v => Digits(v).Length)).Select(c => c.Index).DefaultIfEmpty(-1).First();
        if (number < 0) return null;

        bool IsWord(string v) => v.Length > 1 && v.All(ch => char.IsLetter(ch) || ch is ' ' or '.' or '-' or '\'');
        var words = Enumerable.Range(0, width).Where(c => c != number && Mostly(Column(c), IsWord)).ToList();
        if (words.Count == 0) return null;
        var split = !Mostly(Column(words[0]), v => v.Contains(' ')) && words.Contains(words[0] + 1);
        var name = words[0];
        var last = split ? name + 1 : -1;

        var rest = Enumerable.Range(0, width).Where(c => c != number && c != name && c != last)
            .Select(c => (Index: c, Values: Column(c))).Where(c => c.Values.Count > 0 && c.Values.All(v => v.Length <= 6) && (c.Index > name || !IsOrder(c.Values))).ToList();
        return new Columns(number, name, last, rest.Count == 1 ? rest[0].Index : -1);
    }

    /// <summary>1, 2, 3… diye giden sütun: sıra numarası.</summary>
    private static bool IsOrder(IEnumerable<string> values) =>
        values.Where(v => v.All(char.IsAsciiDigit)).Select((v, i) => v == (i + 1).ToString(CultureInfo.InvariantCulture)).All(same => same);

    /// <summary>"Öğrenci No." → "ogrenci no": başlıklar harf büyüklüğünden, Türkçe harflerden ve noktalamadan bağımsız karşılaştırılır.</summary>
    private static string Fold(string head)
    {
        var text = new StringBuilder();
        foreach (var c in head.ToLower(Turkish))
            text.Append(c switch { 'ı' => 'i', 'ş' => 's', 'ğ' => 'g', 'ö' => 'o', 'ü' => 'u', 'ç' => 'c', _ => char.IsLetterOrDigit(c) ? c : ' ' });
        return ExamNaming.Clean(text.ToString());
    }
}

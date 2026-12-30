using System.Text.Json;
using System.Text.Json.Serialization;

namespace OptikSinav.BLL.WordPapers;

/// <summary>Biçimi aynı olan yazı parçası veya bir resim. Ekrandaki kutudan (word-paper.js) bu biçimde gelir, bu biçimde saklanır.</summary>
public sealed record PaperRun
{
    [JsonPropertyName("t")] public string Text { get; init; } = "";
    [JsonPropertyName("b")] public bool Bold { get; init; }
    [JsonPropertyName("i")] public bool Italic { get; init; }
    [JsonPropertyName("u")] public bool Underline { get; init; }

    /// <summary>Renkli yazı veya boyalı zemin. Basılmaz; öğretmenin doğru şıkkı böyle belirttiğini anlamaya yarar.</summary>
    [JsonPropertyName("m")] public bool Marked { get; init; }

    /// <summary>"sup" üst simge, "sub" alt simge.</summary>
    [JsonPropertyName("s")] public string? Script { get; init; }

    /// <summary>Resmin dosya adı (<see cref="WordPaperStore"/>); W ve H Word'deki boyutu (mm).</summary>
    [JsonPropertyName("img")] public string? Image { get; init; }
    [JsonPropertyName("w")] public double W { get; init; }
    [JsonPropertyName("h")] public double H { get; init; }
}

/// <summary>Bir paragraf (Runs) veya tablo (Rows: satır → hücre → hücrenin paragrafları).</summary>
public sealed record PaperBlock
{
    [JsonPropertyName("runs")] public List<PaperRun>? Runs { get; init; }
    [JsonPropertyName("rows")] public List<List<List<PaperBlock>>>? Rows { get; init; }
}

/// <summary>Yapıştırılan içeriğin saklanışı ve sınırları.</summary>
public static class PaperContent
{
    /// <summary>Alınamayan resmin yerine word-paper.js'in yazdığı yazı.</summary>
    public const string MissingPicture = "[resim]";

    private const int MaxText = 300_000, MaxPieces = 30_000, MaxRows = 60, MaxCells = 12;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public static string ToJson(IReadOnlyList<PaperBlock> blocks) => JsonSerializer.Serialize(blocks, Options);

    public static List<PaperBlock> FromJson(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<PaperBlock>>(json, Options) ?? [];

    /// <summary>
    /// Tarayıcıdan gelen içeriği denetler: çok uzunsa null döner; bilinmeyen resimleri ve boş parçaları atar, tablodaki tabloyu
    /// paragraflara çevirir.
    /// </summary>
    public static List<PaperBlock>? Clean(IEnumerable<PaperBlock>? blocks, Func<string, bool> imageExists)
    {
        int text = 0, pieces = 0;
        var result = Blocks(blocks ?? [], nested: false).ToList();
        return text > MaxText || pieces > MaxPieces ? null : result;

        IEnumerable<PaperBlock> Blocks(IEnumerable<PaperBlock?> source, bool nested)
        {
            foreach (var block in source)
            {
                if (block?.Rows is { } rows)
                {
                    var cleaned = rows.Take(MaxRows).Select(r => (r ?? []).Take(MaxCells).Select(c => Blocks(c ?? [], nested: true).ToList()).ToList()).Where(r => r.Count > 0).ToList();
                    if (nested) foreach (var inner in cleaned.SelectMany(r => r).SelectMany(c => c)) yield return inner;
                    else if (cleaned.Count > 0) yield return new PaperBlock { Rows = cleaned };
                }
                else yield return new PaperBlock { Runs = [.. (block?.Runs ?? []).Select(Run).OfType<PaperRun>()] };
            }
        }

        PaperRun? Run(PaperRun? run)
        {
            if (run is null || text > MaxText || ++pieces > MaxPieces) return null;
            if (run.Image is { } image)
                return imageExists(image) ? new PaperRun { Text = RichText.Picture.ToString(), Image = image, W = Size(run.W), H = Size(run.H) } : null;
            // EnumerateRunes yarım kalmış karakterleri (eşsiz surrogate) düzeltir; bunlar Word belgesine yazılamaz.
            var plain = new string([.. string.Concat((run.Text ?? "").EnumerateRunes()).Where(c => c is not ('\u200B' or '\u00AD' or '\uFEFF' or '\uFFFE' or '\uFFFF' or RichText.Picture))
                .Select(c => c is '\u00A0' or '\r' or '\n' or '\u2007' or '\u202F' ? ' ' : c).Where(c => c == '\t' || !char.IsControl(c))]);
            text += plain.Length;
            return plain.Length == 0 ? null : run with { Text = plain, W = 0, H = 0, Script = run.Script is "sup" or "sub" ? run.Script : null };
        }

        static double Size(double mm) => double.IsFinite(mm) ? Math.Clamp(Math.Round(mm, 2), 2, 400) : 40;
    }
}

/// <summary>Biçimli tek paragraf. Metin üzerinde bulunan yerler (soru numarası, şık harfi) biçim korunarak kesilebilir.</summary>
public sealed class RichText(IEnumerable<PaperRun> runs)
{
    /// <summary>Resmin metindeki karşılığı.</summary>
    public const char Picture = '\uFFFC';

    public static readonly RichText Empty = new([]);

    public IReadOnlyList<PaperRun> Runs { get; } = [.. runs.Where(r => r.Text.Length > 0)];

    public string Text => _text ??= string.Concat(Runs.Select(r => r.Text));
    private string? _text;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);

    public RichText Slice(int start, int? end = null)
    {
        var to = end ?? Text.Length;
        var kept = new List<PaperRun>();
        var at = 0;
        foreach (var run in Runs)
        {
            int from = Math.Max(start, at), until = Math.Min(to, at + run.Text.Length);
            if (until > from) kept.Add(run with { Text = run.Text[(from - at)..(until - at)] });
            at += run.Text.Length;
        }
        return new RichText(kept);
    }

    public RichText Trim()
    {
        var start = Text.Length - Text.TrimStart().Length;
        return Slice(start, Math.Max(start, Text.TrimEnd().Length));
    }

    public RichText Append(RichText other) => IsEmpty ? other : other.IsEmpty ? this : new([.. Runs, new PaperRun { Text = " " }, .. other.Runs]);

    public RichText With(Func<PaperRun, PaperRun> change) => new(Runs.Select(change));

    /// <summary>Verilen yerdeki harfin biçimi.</summary>
    public PaperRun? RunAt(int index)
    {
        foreach (var run in Runs)
        {
            if (index < run.Text.Length) return run;
            index -= run.Text.Length;
        }
        return null;
    }
}

/// <summary>Sorunun bir parçası: paragraf veya tablo.</summary>
public sealed record PaperPiece(RichText Text, List<List<List<RichText>>>? Table = null)
{
    public string Plain => Table is null ? Text.Text : string.Join(" | ", Table.SelectMany(r => r).Select(c => string.Join(" ", c.Select(p => p.Text))));
}

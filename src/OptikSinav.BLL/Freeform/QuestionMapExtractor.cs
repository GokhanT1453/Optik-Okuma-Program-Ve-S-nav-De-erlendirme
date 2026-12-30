using System.Text.RegularExpressions;
using OptikSinav.Omr;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace OptikSinav.BLL.Freeform;

/// <summary>
/// Öğretmenin sınav PDF'inden soru haritasını çıkarır. OCR kullanılmaz: Word'den "PDF olarak kaydet" ile üretilen
/// dosyalarda metin ve konumları PDF'in içinde hazırdır (PdfPig ile okunur).
///
/// Tanınan biçimler:
///  • Soru numarası (satır başında): "1.", "1)", "12-", "Soru 3", "SORU 3:"
///  • Şık: "A)", "a)", "(A)", "A.", "A-" — şık metni bitişik de olabilir ("A)Ankara")
/// Okuma sırası sayfa → sütun → yukarıdan aşağı; iki sütunlu sınavlar soru numaralarının konumundan anlaşılır.
/// Şıklar, kendinden önceki en yakın sorunun A, B, C… sırasına eklenir.
/// </summary>
public static partial class QuestionMapExtractor
{
    private const double PtToMm = 25.4 / 72.0;
    public const int MaxPages = 10;

    [GeneratedRegex(@"^(\d{1,3})[\.\)\-](.*)$")]
    private static partial Regex QuestionNumberRegex();

    [GeneratedRegex(@"^(?:soru|SORU|Soru)[\-]?(\d{1,3})?[\.\):]?$")]
    private static partial Regex SoruWordRegex();

    [GeneratedRegex(@"^(\d{1,3})[\.\):]?$")]
    private static partial Regex BareNumberRegex();

    // Büyük harf: "A)" "A." "A-" "(A)"; küçük harf yalnızca ")" ile (cümle içindeki "a." karışmasın)
    [GeneratedRegex(@"^(?:\(([A-Ea-e])\)|([A-E])[\)\.\-]|([a-e])\))")]
    private static partial Regex OptionRegex();

    private sealed record Item(int Page, double X, double Y, double W, double H, int? Number, char? Letter)
    {
        public int Column { get; set; }
    }

    public static FreeformMap Extract(byte[] pdf, int optionCount)
    {
        var map = new FreeformMap();
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(pdf);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            map.Errors.Add("PDF açılamadı. Dosyanın bozuk veya şifreli olmadığından emin olun.");
            return map;
        }

        using (document)
        {
            map.PageCount = document.NumberOfPages;
            if (map.PageCount == 0) { map.Errors.Add("PDF'te sayfa yok."); return map; }
            if (map.PageCount > MaxPages) { map.Errors.Add($"En fazla {MaxPages} sayfalık sınav desteklenir."); return map; }

            var items = new List<Item>();
            var anyText = false;

            foreach (var page in document.GetPages())
            {
                var widthMm = page.Width * PtToMm;
                var heightMm = page.Height * PtToMm;
                if (!FreeformLayout.IsA4Portrait(widthMm, heightMm))
                {
                    map.Errors.Add($"Sayfa {page.Number}: A4 dikey olmalı ({widthMm:0}×{heightMm:0} mm bulundu).");
                    continue;
                }

                var words = page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text)).ToList();
                anyText |= words.Count > 0;
                CheckMargins(page, words, map);
                items.AddRange(FindItems(page, words));
            }

            if (!anyText)
            {
                map.Errors.Add("PDF'te okunabilir metin yok (taranmış görüntü olabilir). Sınavı Word'de açıp 'PDF olarak kaydet' ile oluşturun.");
                return map;
            }

            AssignColumns(items);
            BuildQuestions(items, optionCount, map);
        }

        return map;
    }

    private static IEnumerable<Item> FindItems(Page page, List<Word> words)
    {
        var lines = GroupLines(words);
        var pageWidth = page.Width;

        foreach (var line in lines)
        {
            for (var i = 0; i < line.Count; i++)
            {
                var word = line[i];
                var text = word.Text.Trim();
                var gapBefore = i == 0 ? double.MaxValue : word.BoundingBox.Left - line[i - 1].BoundingBox.Right;
                var startsColumn = i == 0 || gapBefore > pageWidth * 0.12;

                // Soru numarası: satır/sütun başında
                if (startsColumn)
                {
                    var m = QuestionNumberRegex().Match(text);
                    if (m.Success && !char.IsDigit(m.Groups[2].Value.FirstOrDefault()))
                    {
                        yield return ToItem(page, Prefix(word, m.Groups[1].Length + 1), int.Parse(m.Groups[1].Value), null);
                        continue;
                    }

                    var s = SoruWordRegex().Match(text);
                    if (s.Success)
                    {
                        if (s.Groups[1].Success)
                        {
                            yield return ToItem(page, word.BoundingBox, int.Parse(s.Groups[1].Value), null);
                            continue;
                        }
                        if (i + 1 < line.Count && BareNumberRegex().Match(line[i + 1].Text.Trim()) is { Success: true } n)
                        {
                            yield return ToItem(page, word.BoundingBox, int.Parse(n.Groups[1].Value), null);
                            i++;
                            continue;
                        }
                    }
                }

                // Şık harfi: satırın herhangi bir yerinde (A) ... B) ... aynı satırda olabilir)
                var o = OptionRegex().Match(text);
                if (o.Success)
                {
                    var letter = char.ToUpperInvariant((o.Groups[1].Success ? o.Groups[1] : o.Groups[2].Success ? o.Groups[2] : o.Groups[3]).Value[0]);
                    // "A." biçiminde ve devamında harf varsa (ör. "A.Ş.") şık sayılmaz
                    if (o.Value.EndsWith('.') && text.Length > o.Value.Length && char.IsLetter(text[o.Value.Length])) continue;
                    yield return ToItem(page, Prefix(word, o.Value.Length), null, letter);
                }
            }
        }
    }

    /// <summary>Kelimeleri satırlara ayırır (yukarıdan aşağı), satır içinde soldan sağa sıralar.</summary>
    private static List<List<Word>> GroupLines(List<Word> words)
    {
        var lines = new List<List<Word>>();
        foreach (var w in words.OrderByDescending(w => w.BoundingBox.Bottom))
        {
            var height = Math.Max(1, w.BoundingBox.Height);
            var line = lines.FirstOrDefault(l => Math.Abs(l[0].BoundingBox.Bottom - w.BoundingBox.Bottom) < height * 0.5);
            if (line is null) lines.Add(line = []);
            line.Add(w);
        }
        foreach (var l in lines) l.Sort((a, b) => a.BoundingBox.Left.CompareTo(b.BoundingBox.Left));
        return lines;
    }

    /// <summary>Kelimenin ilk <paramref name="length"/> harfinin kutusu (ör. "A)Ankara" → yalnızca "A)").</summary>
    private static PdfRectangle Prefix(Word word, int length)
    {
        var letters = word.Letters.Take(Math.Max(1, length)).ToList();
        if (letters.Count == 0) return word.BoundingBox;
        return new PdfRectangle(
            letters.Min(l => l.BoundingBox.Left), letters.Min(l => l.BoundingBox.Bottom),
            letters.Max(l => l.BoundingBox.Right), letters.Max(l => l.BoundingBox.Top));
    }

    private static Item ToItem(Page page, PdfRectangle box, int? number, char? letter) =>
        new(page.Number,
            box.Left * PtToMm,
            (page.Height - box.Top) * PtToMm,
            Math.Max(0.5, box.Width * PtToMm),
            Math.Max(0.5, box.Height * PtToMm),
            number, letter);

    /// <summary>Soru numaraları sayfanın iki yarısında da varsa sınav iki sütunludur.</summary>
    private static void AssignColumns(List<Item> items)
    {
        foreach (var pageItems in items.GroupBy(i => i.Page))
        {
            var numbers = pageItems.Where(i => i.Number is not null).ToList();
            var right = numbers.Where(i => i.X > FreeformLayout.PageWidth * 0.45).ToList();
            var left = numbers.Where(i => i.X < FreeformLayout.PageWidth * 0.35).ToList();
            if (right.Count == 0 || left.Count == 0) continue;

            var split = right.Min(i => i.X) - 2;
            foreach (var item in pageItems) item.Column = item.X >= split ? 1 : 0;
        }
    }

    private static void BuildQuestions(List<Item> items, int optionCount, FreeformMap map)
    {
        FreeformQuestion? current = null;
        var ordered = items.OrderBy(i => i.Page).ThenBy(i => i.Column).ThenBy(i => Math.Round(i.Y, 1)).ThenBy(i => i.X);

        foreach (var item in ordered)
        {
            if (item.Number is { } number)
            {
                current = new FreeformQuestion { Number = number };
                map.Questions.Add(current);
                continue;
            }

            if (current is null) continue; // ilk sorudan önceki "A)" gibi ifadeler (yönerge vb.)
            var letter = item.Letter!.Value;
            var expected = (char)('A' + current.Options.Count);

            if (letter == expected)
            {
                current.Options.Add(new FreeformOption { Letter = letter, Page = item.Page, X = item.X, Y = item.Y, W = item.W, H = item.H });
            }
            else if (letter == 'A')
            {
                // Soru kökünde de "A) ... B) ..." geçiyorsa son grup şıklardır.
                map.Warnings.Add($"Soru {current.Number}: şıklar birden fazla kez algılandı; son grup kullanıldı.");
                current.Options.Clear();
                current.Options.Add(new FreeformOption { Letter = letter, Page = item.Page, X = item.X, Y = item.Y, W = item.W, H = item.H });
            }
        }

        if (map.Questions.Count == 0)
        {
            map.Errors.Add("Hiç soru numarası bulunamadı. Soruların satır başında \"1.\" veya \"1)\" biçiminde numaralandığından emin olun.");
            return;
        }

        foreach (var dup in map.Questions.GroupBy(q => q.Number).Where(g => g.Count() > 1))
            map.Errors.Add($"Soru {dup.Key} birden fazla kez bulundu.");

        foreach (var q in map.Questions)
        {
            if (q.Options.Count < 2)
                map.Errors.Add($"Soru {q.Number}: şıklar bulunamadı (\"A)\" \"B)\" biçiminde yazıldığından emin olun).");
            else if (q.Options.Count != optionCount)
                map.Warnings.Add($"Soru {q.Number}: {q.Options.Count} şık bulundu (sınav tanımında {optionCount}).");
        }

        var numbers = map.Questions.Select(q => q.Number).ToList();
        if (!numbers.SequenceEqual(Enumerable.Range(numbers[0], numbers.Count)))
            map.Warnings.Add("Soru numaraları ardışık değil; okuma sırasını kontrol edin.");
    }

    /// <summary>Çerçevenin basılacağı kenar boşluklarında metin varsa uyarır.</summary>
    private static void CheckMargins(Page page, List<Word> words, FreeformMap map)
    {
        var zones = new[]
        {
            new RectMm(0, 0, FreeformLayout.PageWidth, 17),                         // üst: işaretler + kimlik satırı
            new RectMm(0, FreeformLayout.PageHeight - 15, FreeformLayout.PageWidth, 15), // alt köşe işaretleri
            new RectMm(0, 0, 22, FreeformLayout.PageHeight),                        // sol: QR
            new RectMm(FreeformLayout.PageWidth - 15, 0, 15, FreeformLayout.PageHeight)
        };

        var hit = words.Any(w =>
        {
            var x = w.BoundingBox.Left * PtToMm;
            var y = (page.Height - w.BoundingBox.Top) * PtToMm;
            var r = w.BoundingBox.Right * PtToMm;
            var b = (page.Height - w.BoundingBox.Bottom) * PtToMm;
            return zones.Any(z => x < z.Right && r > z.X && y < z.Bottom && b > z.Y);
        });

        if (hit)
            map.Warnings.Add($"Sayfa {page.Number}: kenar boşluğunda metin var (üst 1,7 cm, sol 2,2 cm, alt/sağ 1,5 cm). Çerçeveyle çakışabilir; kenar boşluklarını en az 2,5 cm yapın.");
    }
}

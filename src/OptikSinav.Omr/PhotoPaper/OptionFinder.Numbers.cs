namespace OptikSinav.Omr.PhotoPaper;

/// <summary>
/// Soruların kâğıtta basılı numaraları: satır başındaki "7.", "7)", "7-" veya "Soru 7". Rakamlar şık harfleri gibi örneklerle
/// karşılaştırılarak okunur. Numarayı kâğıttaki rakam belirler; komşu soruların numarası yalnızca iki rakam neredeyse eşit
/// benzediğinde (3 mü 8 mi) ve soru metnindeki "1. 2. 3." öncüllerini ayırmada kullanılır.
/// </summary>
internal static partial class OptionFinder
{
    /// <param name="Readings">Rakamların okunabileceği sayılar ve benzerlikleri; en iyisi ilk sırada.</param>
    private sealed record NumberMark(Blob Box, IReadOnlyList<(int Value, double Score)> Readings);

    /// <summary>Elle eklenen sorunun numarası için: şıkkın üstündeki numaralar, yakından uzağa.</summary>
    /// <param name="from">Üstteki sorunun bittiği yer (mm); ondan yukarıya bakılmaz.</param>
    public static IReadOnlyList<int> NumbersAbove(PhotoPage page, RectMm option, double from) =>
        NumberMarks(page, Blobs(page.Ink, page.Image.Width, page.Image.Height), GlyphSamples.Shared)
            .Where(m => m.Box.X0 > (option.X - 40) * Px && m.Box.X0 < (option.X + 10) * Px && m.Box.Cy > from * Px && Before(m.Box, option.X * Px, option.Y * Px, option.Bottom * Px))
            .OrderByDescending(m => m.Box.Cy).Select(m => m.Readings[0].Value).ToList();

    /// <summary>Numara şıkkın üstündeki satırlardan birinde veya aynı satırda solunda mı?</summary>
    private static bool Before(Blob number, double x, double top, double bottom) => number.Cy < top || number.Cy < bottom && number.X1 < x;

    /// <summary>Her soruya kendi bölgesindeki numaralardan birini verir; okunamayanınki null kalır.</summary>
    private static int?[] Numbers(List<Question> questions, List<NumberMark> marks)
    {
        // Yol: şimdiye kadarki en iyi seçimler. Last, son sorunun (okunamadıysa beklenen) numarasıdır.
        var paths = new List<(double Score, int Last, int?[] Numbers)> { (0, 0, []) };
        for (var i = 0; i < questions.Count; i++)
        {
            var (options, column) = questions[i];
            var first = options[0].Glyph;
            var sameColumn = i > 0 && questions[i - 1].Column == column;
            var from = sameColumn ? questions[i - 1].Options.Max(o => o.Box.Y1) : 0;
            var own = marks.Where(m => m.Box.X0 >= column.From && m.Box.X0 < column.To && m.Box.X0 < first.X0 + 10 * Px && m.Box.Cy > from
                                       && first.Y0 - m.Box.Cy < 160 * Px && Before(m.Box, first.X0, first.Y0, first.Y1)).OrderBy(m => m.Box.Cy).ToList();

            var next = paths.Select(p => (Score: p.Score + 0.5, Last: p.Last == 0 ? 0 : p.Last + 1, Numbers: (int?[])[.. p.Numbers, null])).ToList();
            foreach (var mark in own)
                foreach (var (value, likeness) in mark.Readings)
                {
                    var score = likeness + (mark == own[0] ? 0.05 : 0);
                    // Altında, aynı hizada bir sonraki numara da varsa bu, şıkları bulunamamış önceki sorunun numarasıdır.
                    if (own.Any(o => o.Box.Cy > mark.Box.Cy && o.Readings[0].Value == value + 1 && Math.Min(Math.Abs(o.Box.X0 - mark.Box.X0), Math.Abs(o.Box.X1 - mark.Box.X1)) < 3.5 * Px)) score -= 0.25;
                    next.AddRange(paths.Select(p => (p.Score + score + (value == p.Last + 1 ? 0.25 : value > p.Last ? 0.1 : sameColumn ? -0.2 : 0), value, (int?[])[.. p.Numbers, value])));
                }
            paths = next.GroupBy(p => p.Last).Select(g => g.MaxBy(p => p.Score)).ToList();
        }
        return paths.MaxBy(p => p.Score).Numbers;
    }

    private static List<NumberMark> NumberMarks(PhotoPage page, List<Blob> blobs, GlyphSamples samples)
    {
        var image = page.Image;
        var result = new List<NumberMark>();
        var text = blobs.Where(b => b.H <= 7 * Px && b.W <= 12 * Px).OrderBy(b => b.X0).ToList();
        for (var i = 0; i < text.Count; i++)
        {
            var b = text[i];
            if (!DigitSized(b, 3) || b.H < 1.1 * Px || b.H > 6.5 * Px) continue;
            var afterWord = false;
            if (Left(b, i, 2) is { } left && !(afterWord = b.X0 - left.X1 > 0.25 * b.H && IsSoru(left))) continue; // satır başında değil

            var (digits, mark) = Pieces(b);
            var broken = false;
            while (mark is null && Right(digits[^1], i, 0.6 * b.H) is { } next)
            {
                if (IsMark(next, b))
                {
                    // "5"in kopmuş kuyruğu nokta sanılmasın: üstünde veya hemen dibinde bir rakam başlıyorsa işaret değildir.
                    broken = text.Any(t => t.X0 > digits[^1].X1 && t.X0 <= next.X1 + 1 && t.H > 0.6 * b.H && t != next && t.SameLine(b));
                    mark = next;
                    break;
                }
                if (digits.Count < 3 && DigitSized(next, 3) && next.X0 - digits[^1].X1 < 0.35 * b.H && next.H > 0.8 * b.H && next.H < 1.3 * b.H)
                {
                    var (more, end) = Pieces(next);
                    digits.AddRange(more);
                    mark = end;
                    continue;
                }
                broken = next.X0 - digits[^1].X1 < 0.35 * b.H || Read(next) is not null; // "2x" gibi: rakam bir ifadenin parçası
                break;
            }
            if (broken || digits.Count > 3 || mark is null && !afterWord) continue;

            IEnumerable<(int Value, double Sum)> values = [(0, 0)];
            foreach (var d in digits)
            {
                var scores = Read(d);
                values = scores is null ? [] : values.SelectMany(v => Enumerable.Range(0, 10).Where(n => scores[n] >= Math.Max(0.55, scores.Max() - 0.04))
                    .Select(n => (v.Value * 10 + n, v.Sum + scores[n]))).ToList();
            }
            // "1.5 kg" gibi ondalık sayı soru numarası değildir ("1.Aşağıdaki" ise boşluksuz yazılmış numaradır).
            if (mark is { } m && Right(m, i, 0.25 * b.H) is { } tail && DigitSized(tail) && samples.CompareDigits(image, tail.X0, tail.Y0, tail.W, tail.H) is var t && t.Digits.Max() > Math.Max(0.6, t.Other)) continue;

            var readings = values.Where(v => v.Value is > 0 and <= 300).Select(v => (v.Value, Score: v.Sum / digits.Count)).OrderByDescending(v => v.Score).ToList();
            if (readings.Count > 0) result.Add(new NumberMark(digits.Aggregate((x, y) => x.Join(y)), readings));
        }
        return result;

        bool DigitSized(Blob b, int digits = 1) => b.W >= 0.12 * b.H && b.W <= 0.95 * digits * b.H;

        // Rakamlara benzerlikler; parça rakam değilse null.
        double[]? Read(Blob b)
        {
            if (!DigitSized(b)) return null;
            var (scores, other) = samples.CompareDigits(image, b.X0, b.Y0, b.W, b.H);
            var best = Array.IndexOf(scores, scores.Max());
            var alike = best is 0 or 1 or 5 ? 0.12 : 0.05; // "0" ile "O", "1" ile "l", "5" ile "S" ayırt edilemez; "8" ile "s" edilir
            return scores[best] >= 0.6 && scores[best] >= other - alike ? scores : null;
        }

        // Rakamlar birbirine ve yanındaki işarete yapışmış olabilir; tek rakam olarak okunamayan parça ayrılır.
        (List<Blob> Digits, Blob? Mark) Pieces(Blob b)
        {
            if (Read(b) is not null) return ([b], null);
            if (b.W > 0.6 * b.H) // "5)" veya "3-"
            {
                var end = Gap(page, b, b.X0 + (int)(0.5 * b.W), b.X0 + (int)(0.88 * b.W));
                Blob digit = Tight(page, b with { X1 = end - 1 }, 2), sign = Tight(page, b with { X0 = end });
                if (IsMark(sign, digit) && Read(digit) is not null) return ([digit], sign);
            }
            var dot = b.X1 + 1; // buradan sağda yalnızca satır tabanında mürekkep var
            while (dot > b.X0 && !Enumerable.Range(b.Y0, (int)(0.55 * b.H) + 1).Any(y => page.Ink[y * image.Width + dot - 1])) dot--;
            Blob? mark = null;
            var rest = b;
            if (b.X1 + 1 - dot is var tail && tail >= 0.15 * b.H && tail <= 0.7 * b.H)
            {
                dot = Math.Max(dot, b.X1 + 1 - (int)(0.35 * b.H)); // "2" ve "1"in tabanı noktaya katılmasın
                (rest, mark) = (b with { X1 = dot - 1 }, b with { X0 = dot, Y0 = (int)(b.Y0 + 0.55 * b.H) });
            }
            if (Read(rest) is not null) return ([rest], mark);
            if (rest.W < 0.75 * rest.H || rest.W > 1.9 * rest.H) return ([b], null);
            var cut = Gap(page, rest, rest.X0 + (int)(0.35 * rest.W), rest.X0 + (int)(0.65 * rest.W));
            return ([rest with { X1 = cut - 1 }, rest with { X0 = cut }], mark);
        }

        // Aynı satırda solda, harf boyunun `times` katından yakındaki en yakın parça.
        Blob? Left(Blob b, int index, double times)
        {
            Blob? near = null;
            for (var j = index - 1; j >= 0 && text[j].X0 > b.X0 - times * b.H - 12 * Px; j--)
                if (text[j].SameLine(b) && text[j].H > 0.35 * b.H && text[j].X1 < b.X0 + 0.25 * b.W && b.X0 - text[j].X1 < times * b.H && (near is null || text[j].X1 > near.Value.X1)) near = text[j];
            return near;
        }

        Blob? Right(Blob b, int index, double reach)
        {
            for (var j = index + 1; j < text.Count && text[j].X0 <= b.X1 + reach; j++)
                if (text[j].X0 >= b.X1 - 2 && text[j] != b && text[j].SameLine(b with { Y0 = Math.Min(b.Y0, text[index].Y0), Y1 = Math.Max(b.Y1, text[index].Y1) })) return text[j];
            return null;
        }

        bool IsMark(Blob mark, Blob digit)
        {
            if (mark.H <= 0.4 * digit.H && mark.W <= 0.45 * digit.H && mark.Cy > digit.Y0 + 0.2 * digit.H && mark.Y1 <= digit.Y1 + 0.25 * digit.H) return true; // "." veya ":"
            if (mark.H <= 0.3 * digit.H && mark.W <= 0.9 * digit.H && Math.Abs(mark.Cy - digit.Cy) <= 0.25 * digit.H) return true; // "-"
            return mark.H > 1.1 * digit.H && mark.W < 0.5 * mark.H && samples.Likeness(image, mark.X0, mark.Y0, mark.W, mark.H, ')') > 0.5;
        }

        // Numaranın solundaki kelime satır başında ve "Soru" mu?
        bool IsSoru(Blob last)
        {
            var word = new List<Blob> { last };
            while (word.Count < 6 && Left(word[0], text.IndexOf(word[0]), 0.6) is { } previous) word.Insert(0, previous);
            var start = word[0];
            if (word.Count > 5 || (double)(last.X1 - start.X0) / start.H is < 2.5 or > 4.5 || Left(start, text.IndexOf(start), 2) is not null) return false;
            var (s, o) = (start, word.Count > 1 ? word[1] : start);
            if (Joined(start)) // "So" yapışmış
            {
                var cut = Gap(page, start, start.X0 + (int)(0.45 * start.H), start.X0 + start.H);
                (s, o) = (Tight(page, start with { X1 = cut - 1 }), Tight(page, start with { X0 = cut, X1 = Math.Min(start.X1, cut + (int)(0.9 * start.H)) }));
            }
            return Like(s, 'S', 's') && Like(o, 'O', 'o') && (Joined(last) || word.Count == 5 || Like(last, 'U', 'u')); // "U"nun ince sağ çizgisi kopmuşsa beş parça

            static bool Joined(Blob b) => b.W > 1.1 * b.H;
        }

        bool Like(Blob b, char upper, char lower) =>
            Math.Max(samples.Likeness(image, b.X0, b.Y0, b.W, b.H, upper), samples.Likeness(image, b.X0, b.Y0, b.W, b.H, lower)) > 0.6;
    }
}

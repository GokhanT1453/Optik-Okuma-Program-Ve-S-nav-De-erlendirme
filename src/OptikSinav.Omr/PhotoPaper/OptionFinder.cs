namespace OptikSinav.Omr.PhotoPaper;

/// <summary>
/// Soru kâğıdının fotoğrafında "A) B) C) …" şıklarını bulur ve sorulara ayırır. Yazı tanıma programı (OCR) kullanılmaz:
///  1. Sayfadaki harf büyüklüğündeki parçalardan, yanında ")" veya "." olanlar aday sayılır.
///  2. Adayın biçimi A-E harflerinin örnekleriyle karşılaştırılır (<see cref="GlyphSamples"/>). İlk turda güvenle bulunan
///     harfler sayfanın kendi yazı tipini öğretir; ikinci turda karşılaştırma o örneklerle de yapılır.
///  3. Sütunlar aradaki boşluktan ayrılır; adaylar okuma sırasında A, B, C… dizilerine bağlanır. Dizide harfi tam
///     okunamayan aday, yeri ve sırası uyuyorsa kabul edilir.
///  4. Sorunun numarası, üstündeki satır başında basılı rakamdan okunur (OptionFinder.Numbers.cs).
/// Kesinlik iddiası yoktur: sonuç öğretmene gösterilir, eksik soru dokunarak eklenir.
/// </summary>
internal static partial class OptionFinder
{
    private const int Px = PhotoPage.Px;

    /// <summary>Mürekkep parçası (piksel; uçlar dahil).</summary>
    private readonly record struct Blob(int X0, int Y0, int X1, int Y1)
    {
        public int W => X1 - X0 + 1;
        public int H => Y1 - Y0 + 1;
        public double Cy => (Y0 + Y1) / 2.0;
        public bool SameLine(in Blob o) => Math.Min(Y1, o.Y1) - Math.Max(Y0, o.Y0) > 0.3 * Math.Min(H, o.H);
        public Blob Join(in Blob o) => new(Math.Min(X0, o.X0), Math.Min(Y0, o.Y0), Math.Max(X1, o.X1), Math.Max(Y1, o.Y1));
    }

    /// <param name="Glyph">Harfin kendisi; ")" ile bitişik basılmışsa ikisi birden.</param>
    /// <param name="Mark">Harfin yanındaki ")" veya "."; bitişikse null.</param>
    private sealed record Candidate(Blob Glyph, Blob? Mark, bool Dot)
    {
        public bool Merged => Mark is null;
        public Blob Box => Mark is { } m ? Glyph.Join(m) : Glyph;
        public double[] Scores { get; set; } = [];
        public double Other { get; set; }
        public bool Lower { get; set; }

        /// <summary>Kendi başına okunan harf (0 = A); emin olunamıyorsa -1.</summary>
        public int Letter { get; set; } = -1;

        /// <summary>Lekeli basılmış bitişik "E)" gibi: ancak dizide yeri boşsa kullanılır.</summary>
        public bool Weak { get; set; }

        /// <summary>Harfi okunamasa da dizide beklenen harf olabilir mi?</summary>
        public bool CouldBe(int letter) => Weak ? Scores[letter] >= 0.5 && Scores[letter] >= Scores.Max() : Scores[letter] >= 0.45 && !Merged && !Dot;
        public double X => Glyph.X0;
        public double Y => Glyph.Cy;
    }

    /// <summary>Sütunun sol ve sağ sınırı (piksel).</summary>
    private readonly record struct Column(int From, int To);

    private sealed record Question(List<Candidate> Options, Column Column)
    {
        public bool Lower => Options.Count(c => c.Lower) * 2 > Options.Count;
    }

    public static IReadOnlyList<FoundQuestion> Find(PhotoPage page, int optionCount)
    {
        var blobs = Blobs(page.Ink, page.Image.Width, page.Image.Height);
        var samples = GlyphSamples.Shared;
        var candidates = Candidates(page, blobs, samples);
        if (candidates.Count < 2) return [];

        var questions = Group(blobs, candidates, optionCount);
        // Sayfanın kendi yazı tipi: sırası da tutan harfler örnek olur, bütün adaylar yeniden karşılaştırılır.
        var learned = questions.Where(q => q.Options.Count >= 3).SelectMany(q => q.Options.Select((c, i) => (c, i))).Where(x => x.c.Letter == x.i && x.c.Scores[x.i] > 0.7)
            .GroupBy(x => (x.i, x.c.Merged)).SelectMany(g => g.OrderByDescending(x => x.c.Scores[x.i]).Take(4)).ToList();
        if (learned.Count >= 4)
        {
            var own = samples.With([
                .. learned.Select(x => ToSample((char)('A' + x.i), x.c.Glyph, x.c.Lower, x.c.Merged)),
                .. learned.Where(x => x.c is { Dot: false, Mark: not null }).Select(x => ToSample(')', x.c.Mark!.Value))]);
            questions = Group(blobs, Candidates(page, blobs, own), optionCount);
        }

        GlyphSamples.Sample ToSample(char letter, Blob b, bool lower = false, bool merged = false) =>
            new(letter, lower, merged, (double)b.W / b.H, GlyphSamples.Normalize(page.Image, b.X0, b.Y0, b.W, b.H));

        // Soru metnindeki "a) b) c)" öncülleri şık sanılmasın: sayfada hangisi çoksa (büyük/küçük harf) o kalır.
        var lower = questions.Count(q => q.Lower) * 2 > questions.Count;
        questions = questions.Where(q => q.Lower == lower && q.Options.Count >= (q.Options.Any(c => c.Dot || c.Merged) ? 3 : 2)).ToList();
        var numbers = Numbers(questions, NumberMarks(page, blobs, samples));
        return questions.Select((q, n) => new FoundQuestion(q.Options.Select((c, i) => new FoundOption((char)('A' + i), ToMm(c.Box))).ToList(), numbers[n])).ToList();
    }

    public static RectMm? Snap(PhotoPage page, double x, double y)
    {
        double px = x * Px, py = y * Px, reach = 4 * Px;
        var blobs = Blobs(page.Ink, page.Image.Width, page.Image.Height).Where(b => b.H is >= (int)(1.1 * Px) and <= 7 * Px && b.W <= 7 * Px).ToList();
        double Distance(Blob b) => Math.Sqrt(Math.Pow(Math.Max(0, Math.Max(b.X0 - px, px - b.X1)), 2) + Math.Pow(Math.Max(0, Math.Max(b.Y0 - py, py - b.Y1)), 2))
                                   + 0.2 * (Math.Abs((b.X0 + b.X1) / 2.0 - px) + Math.Abs(b.Cy - py));
        var near = blobs.Where(b => Distance(b) < reach).OrderBy(Distance).Take(1).ToList();
        if (near.Count == 0) return null;

        // Parantezin kendisine dokunulmuşsa soldaki harf alınır; harfe dokunulmuşsa bitişik işaret kutuya katılır.
        var letter = near[0];
        if (letter.W < 0.45 * letter.H && blobs.Where(b => b.X1 < letter.X0 + 2 && b.SameLine(letter) && letter.X0 - b.X1 < 0.5 * b.H).OrderByDescending(b => b.X1).Take(1).ToList() is [var left])
            letter = left;
        var mark = blobs.Where(b => b.X0 > letter.X1 - 2 && b.X0 - letter.X1 < 0.45 * letter.H && b.SameLine(letter) && b.W < 0.5 * b.H).Take(1).ToList();
        return ToMm(mark.Count == 1 ? letter.Join(mark[0]) : letter);
    }

    private static RectMm ToMm(Blob b) => new(Math.Round((double)b.X0 / Px, 2), Math.Round((double)b.Y0 / Px, 2), Math.Round((double)b.W / Px, 2), Math.Round((double)b.H / Px, 2));

    // ------------------------------------------------------------------ 1. Adaylar

    private static List<Candidate> Candidates(PhotoPage page, List<Blob> blobs, GlyphSamples samples)
    {
        var image = page.Image;
        var result = new List<Candidate>();
        var sorted = blobs.OrderBy(b => b.X0).ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            var b = sorted[i];
            if (b.H < 1.1 * Px || b.H > 6.5 * Px || b.W < 0.5 * Px || b.W > 1.9 * b.H) continue;

            // Harften önce boşluk veya "(" olmalı: "HTML)" gibi kelime sonları elenir.
            Blob? before = null, after = null;
            for (var j = i - 1; j >= 0 && sorted[j].X0 > b.X0 - 40 * Px; j--)
                if (sorted[j].SameLine(b) && sorted[j].H > 0.35 * b.H && sorted[j].X1 < b.X0 + 0.25 * b.W && (before is null || sorted[j].X1 > before.Value.X1)) before = sorted[j];
            for (var j = i + 1; j < sorted.Count && sorted[j].X0 < b.X1 + 0.6 * b.H; j++)
                if (sorted[j].X0 >= b.X1 - 0.15 * b.W && Math.Min(sorted[j].Y1, b.Y1) >= Math.Max(sorted[j].Y0, b.Y0)) { after = sorted[j]; break; }
            if (before is { } p && b.X0 - p.X1 < 0.3 * b.H && !(p.W < 0.55 * p.H && p.H >= b.H && samples.Read(image, p.X0, p.Y0, p.W, p.H).Char == '(')) continue;

            var found = new List<Candidate>();
            if (after is { } a)
            {
                var gap = a.X0 - b.X1;
                if (a.H >= 0.6 * b.H && a.H <= 2.1 * b.H && a.W < 0.55 * a.H && gap <= 0.5 * b.H && IsBracket(a, i))
                    found.Add(new Candidate(b, a, false));
                else if (a.H <= 0.4 * b.H && a.W <= 0.4 * b.H && gap <= 0.4 * b.H && Math.Abs(a.Y1 - b.Y1) <= 0.2 * b.H)
                    found.Add(new Candidate(b, a, true));
            }
            if (found.Count == 0 && b.W > 0.6 * b.H && !Continues(b, i)) // "B)" bitişik basılmış veya bulanık çekimde yapışmış olabilir
            {
                found.Add(new Candidate(b, null, false));
                if (Torn(b) is { } torn) found.Add(torn);
            }
            foreach (var c in found) Score(c, image, samples);
            if (found.Where(Accepted).MaxBy(c => c.Scores.Max()) is { } best) result.Add(best);
            else if (found.Find(c => c.Merged && c.Scores.Max() >= 0.5) is { } weak)
            {
                (weak.Weak, weak.Letter) = (true, -1);
                result.Add(weak);
            }
        }
        return result;

        static bool Accepted(Candidate c)
        {
            var best = c.Scores.Max();
            if (c.Merged) return best >= 0.7 && best >= c.Other + 0.05;
            return c.Dot ? best >= 0.65 && best >= c.Other : best >= 0.4;
        }

        // Harfe yapışmış parantezi, aradaki en az mürekkepli yerden ayırır; sağdaki parça paranteze benzemiyorsa null.
        Candidate? Torn(Blob b)
        {
            if (b.W < 0.7 * b.H || b.W > 1.4 * b.H) return null;
            var cut = Gap(page, b, b.X0 + (int)(0.55 * b.W), b.X0 + (int)(0.88 * b.W));
            Blob letter = Tight(page, b with { X1 = cut - 1 }, 3), mark = Tight(page, b with { X0 = cut });
            return mark.H >= 0.8 * letter.H && mark.W < 0.55 * mark.H && letter.W > 0.4 * letter.H
                   && samples.Likeness(image, mark.X0, mark.Y0, mark.W, mark.H, ')') >= 0.55 ? new Candidate(letter, mark, false) : null;
        }

        // Bulanık çekimde parantezin kıvrımı kaybolur, "l" veya "I" gibi görünür; ardından boşluk geliyorsa yine parantez sayılır.
        bool IsBracket(Blob mark, int index)
        {
            var (character, score) = samples.Read(image, mark.X0, mark.Y0, mark.W, mark.H);
            if (character == ')') return true;
            if (samples.Likeness(image, mark.X0, mark.Y0, mark.W, mark.H, ')') < Math.Max(0.45, score - 0.2)) return false;
            return !Continues(mark, index);
        }

        // Hemen ardından başka harf geliyor: bir kelimenin içidir (baskı lekesi harf sayılmaz).
        bool Continues(Blob b, int index)
        {
            for (var j = index + 1; j < sorted.Count && sorted[j].X0 < b.X1 + 0.2 * sorted[index].H; j++)
                if (sorted[j] != b && sorted[j].X0 > b.X0 && sorted[j].H > 0.3 * sorted[index].H && sorted[j].SameLine(b)) return true;
            return false;
        }
    }

    private static void Score(Candidate c, GrayImage image, GlyphSamples samples)
    {
        var read = samples.Compare(image, c.Glyph.X0, c.Glyph.Y0, c.Glyph.W, c.Glyph.H, c.Merged);
        c.Scores = read.Letters;
        c.Other = read.Other;
        var best = Array.IndexOf(c.Scores, c.Scores.Max());
        c.Lower = read.Lower[best];
        if (c.Scores[best] >= 0.6 && c.Scores[best] >= c.Other - 0.08) c.Letter = best;
    }

    // ------------------------------------------------------------------ 2. Sütunlar ve sorular

    private static List<Question> Group(List<Blob> blobs, List<Candidate> candidates, int optionCount)
    {
        var questions = new List<Question>();
        Split(candidates, 0, int.MaxValue);
        return questions;

        // Şıkların bulunduğu yükseklikte, ortada boydan boya boş şerit varsa ve iki yanında da soru başlıyorsa iki sütundur.
        void Split(List<Candidate> part, int from, int to)
        {
            if (Gutter(part, from, to) is not { } x)
            {
                questions.AddRange(Sequences(part, optionCount).Select(q => new Question(q, new Column(from, to))));
                return;
            }
            Split(part.Where(c => c.X < x).ToList(), from, x);
            Split(part.Where(c => c.X >= x).ToList(), x, to);
        }

        int? Gutter(List<Candidate> part, int from, int to)
        {
            // Yalnızca ardından B gelen A'lar: sayfa başındaki ortalanmış başlık ("… BÖLÜMÜ VİZE SINAVI") aralığı kapatmasın.
            var starts = part.Where(c => c.Letter == 0 && part.Any(b => b.Letter == 1 && (SameRow(c, b) ? b.X > c.X : Aligned(c, b) && b.Y > c.Y && b.Y - c.Y < 45 * Px))).ToList();
            if (starts.Count < 2) return null;
            double top = starts.Min(c => c.Y) - Px, last = starts.Max(c => c.Y) + 25 * Px, bottom = part.Where(c => c.Y < last).Max(c => c.Y) + Px;
            // Sütunları ayıran dikey çizgi, sayfa çerçevesi ve fotoğrafta kâğıdın altında kalan masa kenarı boşluğu bozmaz.
            var inside = blobs.Where(b => b.X0 >= from && b.X1 <= to && b.Cy > top && b.Cy < bottom && b.W < 100 * Px && !(b.H > 25 * Px && b.W < 1.5 * Px)).ToList();
            if (inside.Count == 0) return null;
            int left = inside.Min(b => b.X0), right = inside.Max(b => b.X1), width = right - left;
            if (width < 60 * Px) return null;

            var used = new int[width + 1];
            foreach (var b in inside) for (var x = b.X0; x <= b.X1; x++) used[x - left] += b.H;
            var limit = 0.03 * (bottom - top); // araya giren bir iki satır (bölüm başlığı gibi) hoş görülür
            (int At, int Length) best = (0, 0);
            for (int x = (int)(0.22 * width), run = 0; x <= 0.78 * width; x++)
            {
                run = used[x] <= limit ? run + 1 : 0;
                if (run > best.Length) best = (x, run);
            }
            if (best.Length < 2.5 * Px) return null;
            var split = left + best.At - best.Length / 2;
            return starts.Any(c => c.X < split) && starts.Any(c => c.X >= split) ? split : null;
        }
    }

    /// <summary>Bir sütundaki adayları okuma sırasıyla A, B, C… dizilerine ayırır.</summary>
    private static List<List<Candidate>> Sequences(List<Candidate> column, int optionCount)
    {
        var order = ReadingOrder(column);
        var questions = new List<List<Candidate>>();
        List<Candidate>? current = null;

        for (var i = 0; i < order.Count; i++)
        {
            var c = order[i];
            var expected = current?.Count ?? 0;
            if (c.Letter == 0)
            {
                // "D) Celal" içindeki "al" bazen "a)" gibi okunur: ardından yarım kalan sorunun beklenen şıkkı geliyorsa yeni soru değildir.
                if (current is not null && expected >= 2 && expected < optionCount && Next(i) is { } after && after.Letter == expected && Belongs(after, current)) continue;
                questions.Add(current = [c]);
                continue;
            }
            if (current is null || expected >= optionCount)
            {
                // Harfi okunamayan bir "A": ardından B geliyorsa yeni sorunun başıdır.
                if (c.Letter < 0 && (c.Weak ? c.CouldBe(0) : c.Scores[0] >= 0.4) && Next(i) is { Letter: 1 } b && (Aligned(c, b) || SameRow(c, b))) questions.Add(current = [c]);
                continue;
            }
            if (c.Letter == expected && Belongs(c, current))
            {
                current.Add(c);
                continue;
            }
            // Harf başka bir şeye benzetildi ama yeri ve sırası uyuyor: önündeki ve ardındaki şıklar tanığıdır.
            var next = Next(i);
            var follows = expected == optionCount - 1 ? next is null || next.Letter <= 0 : next?.Letter == expected + 1;
            if (c.CouldBe(expected) && follows && Belongs(c, current)) current.Add(c);
        }
        return questions;

        Candidate? Next(int i) => order.Skip(i + 1).FirstOrDefault(c => !c.Weak);
    }

    private static bool Aligned(Candidate a, Candidate b) => Math.Abs(a.X - b.X) < 2.0 * Px;
    private static bool SameRow(Candidate a, Candidate b) => Math.Abs(a.Y - b.Y) < 0.8 * Math.Max(a.Glyph.H, b.Glyph.H);

    /// <summary>Şık, sorunun önceki şıklarıyla aynı satırda veya aynı hizada (ya da bir alt satırda) mı?</summary>
    private static bool Belongs(Candidate c, List<Candidate> question)
    {
        var last = question[^1];
        if (question.Count != 2 && c.Lower != question[0].Lower) return false; // "C" ile "c" ayırt edilemez, ötekiler edilir
        if (!c.Lower && !c.Merged && !question[0].Merged && Math.Abs(c.Glyph.H - question[0].Glyph.H) > 0.2 * question[0].Glyph.H) return false; // aynı puntoda
        if (c.Y - last.Y > 45 * Px) return false; // araya şekil veya uzun şık metni girebilir, ama sayfanın başka yeri olamaz
        return SameRow(c, last) ? c.X > last.X : c.Y > last.Y && question.Any(q => Aligned(q, c));
    }

    private static List<Candidate> ReadingOrder(List<Candidate> column)
    {
        var rows = new List<List<Candidate>>();
        foreach (var c in column.OrderBy(c => c.Y))
        {
            if (rows.Count > 0 && SameRow(rows[^1][^1], c)) rows[^1].Add(c);
            else rows.Add([c]);
        }
        return rows.SelectMany(r => r.OrderBy(c => c.X)).ToList();
    }

    // ------------------------------------------------------------------ Mürekkep parçaları

    /// <summary>Birbirine yapışmış iki parçanın ayrılacağı yer: iki sütun arasında en az mürekkepli olan.</summary>
    private static int Gap(PhotoPage page, Blob b, int from, int to) =>
        Enumerable.Range(from, Math.Min(to, b.X1) - from + 1).MinBy(x => Enumerable.Range(b.Y0, b.H).Count(y => page.Ink[y * page.Image.Width + x]));

    /// <summary>Kutuyu, içindeki mürekkebin sınırlarına daraltır.</summary>
    /// <param name="row">Üstte ve altta bundan az mürekkepli satırlar atılır (komşu parçadan kalan uçlar).</param>
    private static Blob Tight(PhotoPage page, Blob b, int row = 1)
    {
        bool Ink(int x, int y) => page.Ink[y * page.Image.Width + x];
        var rows = Enumerable.Range(b.Y0, b.H).Where(y => Enumerable.Range(b.X0, b.W).Count(x => Ink(x, y)) >= row).ToList();
        if (rows.Count == 0) return b;
        b = b with { Y0 = rows[0], Y1 = rows[^1] };
        var columns = Enumerable.Range(b.X0, b.W).Where(x => Enumerable.Range(b.Y0, b.H).Any(y => Ink(x, y))).ToList();
        return b with { X0 = columns[0], X1 = columns[^1] };
    }

    private static List<Blob> Blobs(bool[] ink, int w, int h)
    {
        var seen = new bool[ink.Length];
        var result = new List<Blob>();
        var stack = new Stack<int>();
        for (var start = 0; start < ink.Length; start++)
        {
            if (!ink[start] || seen[start]) continue;
            int x0 = w, y0 = h, x1 = 0, y1 = 0, count = 0;
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                int x = i % w, y = i / w;
                count++;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                    for (var nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                    {
                        var n = ny * w + nx;
                        if (ink[n] && !seen[n]) { seen[n] = true; stack.Push(n); }
                    }
            }
            if (count >= 4) result.Add(new Blob(x0, y0, x1, y1));
        }
        return result;
    }
}

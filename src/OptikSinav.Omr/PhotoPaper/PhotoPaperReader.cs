using OptikSinav.Omr.Templates;

namespace OptikSinav.Omr.PhotoPaper;

/// <summary>Öğrenci kâğıdının bir sayfası: hangi kayıtlı sayfa olduğu bulunmuş ve onun düzlemine getirilmiş.</summary>
/// <param name="Page">Kayıtlı sayfanın sırası (0'dan).</param>
/// <param name="Share">Baskıdaki ayırt edici noktaların bulunan payı.</param>
public sealed record MatchedPage(int Page, double Share, GrayImage Image, bool[] Ink)
{
    /// <summary>Sayfanın bir bölümü (el yazısı ad-soyad, numara).</summary>
    public byte[] Crop(RectMm area)
    {
        const int px = PhotoPage.Px;
        int x0 = Math.Clamp((int)(area.X * px), 0, Image.Width - 1), y0 = Math.Clamp((int)(area.Y * px), 0, Image.Height - 1);
        int w = Math.Clamp((int)(area.Width * px), 1, Image.Width - x0), h = Math.Clamp((int)(area.Height * px), 1, Image.Height - y0);
        var pixels = new byte[w * h];
        for (var y = 0; y < h; y++) Array.Copy(Image.Pixels, (y0 + y) * Image.Width + x0, pixels, y * w, w);
        return GrayImage.EncodePng(w, h, pixels);
    }
}

/// <summary>
/// Kamerayla kaydedilmiş soru kâğıdını okur. Kâğıtta karekod ve köşe işareti yoktur; öğrencinin fotoğrafı, kayıtlı sayfaların
/// baskısıyla eşleştirilir. Kâğıt kıvrık olabildiği için her şıkta basılı harfe göre küçük kayma ayrıca bulunur, sonra boş
/// kâğıtta olmayan mürekkep ölçülür (ölçü ve eşikler <see cref="FreeformReader"/> ile aynıdır).
/// </summary>
public static class PhotoPaperReader
{
    private const int Px = PhotoPage.Px;

    // Harfin çevresinde bakılan bölge (mm); bölge komşu şıkka daha yakın noktaları almaz.
    private const double RoiLeft = 3.2, RoiRight = 4.0, RoiVertical = 2.6;

    /// <summary>Basılı harfin öğrenci kâğıdında bulunması beklenen en küçük payı; altındaysa şık orada değildir.</summary>
    private const double LetterFound = 0.55;

    /// <summary>Bu kadar nokta bulunduysa sayfa bulunmuştur, öteki sayfalar denenmez.</summary>
    private const double SureShare = 0.45;

    /// <summary>
    /// Yazıların en az bu kadarı aynı olmalı. Örnek kâğıtlarda aynı sayfa 0,95-1,00, aynı düzende basılmış başka sınav en çok 0,70 çıkar.
    /// </summary>
    private const double MinSameText = 0.80;

    /// <summary>Fotoğrafın hangi kayıtlı sayfa olduğunu bulur ve düzleştirir; hiçbirine benzemiyorsa null.</summary>
    /// <param name="likely">Önce denenecek sayfa (kâğıtlar çoğunlukla sırayla çekilir).</param>
    public static MatchedPage? Match(byte[] photo, IReadOnlyList<PhotoPage> pages, int likely = 0)
    {
        var luma = GrayImage.Decode(photo, 2400);
        var features = new PrintAligner.Photo(luma);

        var candidates = new List<(int Page, PrintAligner.Alignment Alignment)>();
        foreach (var i in Enumerable.Range(0, pages.Count).OrderBy(i => i == likely ? -1 : i))
        {
            if (PrintAligner.Align(pages[i].Print, features, SureShare) is not { } a) continue;
            candidates.Add((i, a));
            if (a.Share >= SureShare) break;
        }
        foreach (var (i, a) in candidates.OrderByDescending(c => c.Alignment.Share))
        {
            var image = pages[i].Warp(luma, a.H);
            var ink = image.AdaptiveThreshold(15 * Px | 1);
            if (SameText(pages[i], ink) >= MinSameText) return new MatchedPage(i, a.Share, image, ink);
        }
        return null;
    }

    /// <summary>
    /// Düzleştirilmiş fotoğraftaki yazılar kayıtlı sayfadakilerle aynı mı (0-1)? Aynı düzende basılmış başka bir sınavda soru
    /// numaraları ve şık harfleri de aynı yerdedir; onu yalnızca kelimeler ayırır. Sayfaya yayılmış yazı parçaları tek tek, kâğıdın
    /// kıvrımı kadar kaydırılarak karşılaştırılır; el yazısı birkaç parçayı bozabileceği için ortanca alınır.
    /// </summary>
    internal static double SameText(PhotoPage page, bool[] ink)
    {
        const int cw = 16 * Px, ch = 5 * Px, reach = 2 * Px + 2, cells = 90;
        int w = page.Image.Width, h = page.Image.Height;
        var blank = page.Ink;
        var parts = new List<(int X, int Y)>();
        for (var y = reach; y + ch + reach < h; y += ch)
            for (var x = reach; x + cw + reach < w; x += cw)
            {
                var count = 0;
                for (var j = 0; j < ch; j++) for (var i = 0; i < cw; i++) if (blank[(y + j) * w + x + i]) count++;
                if (count is > cw * ch / 25 and < cw * ch / 2) parts.Add((x, y)); // yazı var; dolu bir resim değil
            }
        if (parts.Count == 0) return 0;

        var step = Math.Max(1, parts.Count / (double)cells);
        var scores = Enumerable.Range(0, (int)(parts.Count / step)).Select(i => parts[(int)(i * step)]).AsParallel().Select(p =>
        {
            var points = new List<int>();
            for (var j = 0; j < ch; j++) for (var i = 0; i < cw; i++) if (blank[(p.Y + j) * w + p.X + i]) points.Add((p.Y + j) * w + p.X + i);
            int best = -1, shift = 0;
            void Try(int sx, int sy)
            {
                var hits = 0;
                for (var i = 0; i < points.Count; i += 3) if (ink[points[i] + sy * w + sx]) hits++;
                if (hits > best) (best, shift) = (hits, sy * w + sx);
            }
            for (var sy = -reach; sy <= reach; sy += 2) for (var sx = -reach; sx <= reach; sx += 2) Try(sx, sy);
            var (cy, cx) = (Math.DivRem(shift + reach * w + reach, w) is var d ? d.Quotient - reach : 0, (shift + reach * w + reach) % w - reach);
            for (var sy = Math.Max(-reach, cy - 1); sy <= Math.Min(reach, cy + 1); sy++)
                for (var sx = Math.Max(-reach, cx - 1); sx <= Math.Min(reach, cx + 1); sx++) Try(sx, sy);

            // İki yönlü: basılı yazı fotoğrafta var mı, fotoğraftaki yazı baskıda var mı (bir piksel payla)
            var found = points.Count(i => Touches(ink, i + shift));
            int seen = 0, known = 0;
            for (var j = 0; j < ch; j++)
                for (var i = 0; i < cw; i++)
                {
                    var at = (p.Y + j) * w + p.X + i;
                    if (!ink[at + shift]) continue;
                    seen++;
                    if (Touches(blank, at)) known++;
                }
            return seen == 0 ? 0 : Math.Min((double)found / points.Count, (double)known / seen);
        }).ToArray();
        return FreeformReader.Median(scores);

        bool Touches(bool[] mask, int i) => mask[i] || mask[i - 1] || mask[i + 1] || mask[i - w] || mask[i + w];
    }

    /// <param name="matched">Kâğıdın sayfaları (her kayıtlı sayfadan bir tane).</param>
    /// <param name="options">Şıkların yeri; Page 1'den başlar.</param>
    /// <exception cref="OmrException">Bir sayfa kayıtlı sınavın kâğıdı değilse.</exception>
    public static FreeformReadResult ReadAnswers(IReadOnlyList<PhotoPage> pages, IReadOnlyList<MatchedPage> matched, IReadOnlyList<OptionBox> options, int questionCount)
    {
        var measured = options.AsParallel().AsOrdered().Select(o =>
        {
            var student = matched.FirstOrDefault(m => m.Page == o.Page - 1)
                ?? throw new OmrException($"{o.Page}. sayfa okutulmadı. Kâğıdın tüm sayfalarını çekin.");
            return (Option: o, Result: Measure(pages[o.Page - 1], student, o, options));
        }).ToList();

        // Aynı başlıklı başka bir sınavın kâğıdı da "benzer" çıkabilir; şık harfleri yerinde değilse kâğıt bu sınavın değildir.
        foreach (var page in measured.GroupBy(m => m.Option.Page))
        {
            var missing = page.Count(m => m.Result.Letter < LetterFound);
            if (missing > 0.35 * page.Count())
                throw new OmrException($"Fotoğraf kayıtlı soru kâğıdının {page.Key}. sayfasıyla uyuşmuyor ({missing} şık yerinde bulunamadı). Doğru sınavı seçtiğinizden emin olun, kâğıdı düz tutup yeniden çekin.");
        }

        var answers = new char[questionCount];
        var scores = new List<double[]>(questionCount);
        var (margins, unreadable) = (new List<double>(), 0);
        for (var q = 0; q < questionCount; q++)
        {
            var own = measured.Where(m => m.Option.QuestionIndex == q).OrderBy(m => m.Option.Letter).ToList();
            if (own.Count == 0) { answers[q] = '?'; scores.Add([]); continue; }

            var raw = own.Select(m => m.Result.Extra).ToArray();
            var median = FreeformReader.Median(raw);
            var s = raw.Select(v => Math.Max(0, v - median)).ToArray();
            scores.Add(s);
            var (mark, margin) = FreeformReader.Classify(s);
            answers[q] = mark >= 0 ? own[mark].Option.Letter : (char)(-mark);

            // Harfi görünmeyen şık (parmak, katlanmış köşe, parlama) işaretsiz sayılmaz; kullanıcı kâğıda bakar.
            if (own.Any(m => m.Result.Letter < LetterFound) && (mark < 0 || own[mark].Result.Letter < LetterFound))
            {
                answers[q] = '?';
                unreadable++;
                margin = 0;
            }
            margins.Add(margin);
        }

        var warnings = new List<string>();
        var unclear = answers.Count(c => c == '?') - unreadable;
        if (unreadable > 0) warnings.Add($"{unreadable} soru fotoğrafta net görünmüyor; kâğıda bakıp yazın veya yeniden çekin.");
        if (unclear > 0) warnings.Add($"{unclear} soruda belirsiz işaret.");
        if (answers.Count(c => c == '*') is > 0 and var multiple) warnings.Add($"{multiple} soruda birden fazla şık işaretlenmiş.");

        return new FreeformReadResult
        {
            Answers = new string(answers),
            Confidence = Math.Round(margins.Count == 0 ? 0 : Math.Clamp(margins.Min(), 0, 1), 3),
            Warnings = warnings,
            Scores = scores
        };
    }

    /// <summary>Bir şıkkın çevresine eklenen mürekkep (mm²) ve basılı harfin orada bulunan payı.</summary>
    private static (double Extra, double Letter) Measure(PhotoPage page, MatchedPage student, OptionBox option, IReadOnlyList<OptionBox> options)
    {
        int w = page.Image.Width, h = page.Image.Height;
        bool[] blank = page.Ink, ink = student.Ink;
        var l = option.Label;

        // 1. Kâğıdın kıvrımı: şık ve yanındaki yazı, boş kâğıttaki biçimine en çok nerede uyuyor?
        var print = Points(l.X - 1, l.Y - 1.2, l.Right + 14, l.Bottom + 1.2);
        var letter = Points(l.X - 0.2, l.Y - 0.2, l.Right + 0.2, l.Bottom + 0.2);
        if (letter.Count == 0) return (0, 0);
        const int reach = 2 * Px + 2;
        int best = int.MinValue, dx = 0, dy = 0;
        for (var sy = -reach; sy <= reach; sy++)
            for (var sx = -reach; sx <= reach; sx++)
            {
                var hits = 0;
                for (var i = 0; i < print.Count; i += 2)
                {
                    int x = print[i].X + sx, y = print[i].Y + sy;
                    if (x >= 0 && x < w && y >= 0 && y < h && ink[y * w + x]) hits++;
                }
                var score = hits * 100 - (Math.Abs(sx) + Math.Abs(sy)); // eşitlikte en az kayan
                if (score > best) (best, dx, dy) = (score, sx, sy);
            }
        var found = (double)letter.Count(p => Near(ink, p.X + dx, p.Y + dy, 1)) / letter.Count;

        // 2. Fazladan mürekkep: harfin dışında basılı yazıya yakın olmayan pikseller, harfin içinde mürekkep miktarı farkı
        var rivals = options.Where(o => o != option && o.Page == option.Page && Math.Abs(o.Label.Y - l.Y) < 12 && Math.Abs(o.Label.X - l.X) < 14)
            .Select(o => (X: (o.Label.X + o.Label.Right) / 2 * Px, Y: (o.Label.Y + o.Label.Bottom) / 2 * Px)).ToArray();
        double cx = (l.X + l.Right) / 2 * Px, cy = (l.Y + l.Bottom) / 2 * Px;
        int ix0 = R(l.X - 0.6), iy0 = R(l.Y - 0.6), ix1 = R(l.Right + 0.6), iy1 = R(l.Bottom + 0.6);
        int ring = 0, innerInk = 0, innerBlank = 0;
        for (var y = Math.Max(0, R(l.Y - RoiVertical)); y <= Math.Min(h - 1, R(l.Bottom + RoiVertical)); y++)
            for (var x = Math.Max(0, R(l.X - RoiLeft)); x <= Math.Min(w - 1, R(l.Right + RoiRight)); x++)
            {
                int xx = x + dx, yy = y + dy;
                var on = xx >= 0 && xx < w && yy >= 0 && yy < h && ink[yy * w + xx];
                if (x >= ix0 && x <= ix1 && y >= iy0 && y <= iy1)
                {
                    if (on) innerInk++;
                    if (blank[y * w + x]) innerBlank++;
                }
                else if (on && !Near(blank, x, y, 5))
                {
                    var mine = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                    if (rivals.All(r => (x - r.X) * (x - r.X) + (y - r.Y) * (y - r.Y) >= mine)) ring++;
                }
            }
        return ((ring + Math.Max(0, innerInk - innerBlank)) / (double)(Px * Px), found);

        static int R(double mm) => (int)(mm * Px);

        List<(int X, int Y)> Points(double x0, double y0, double x1, double y1)
        {
            var points = new List<(int, int)>();
            for (var y = Math.Max(0, R(y0)); y <= Math.Min(h - 1, R(y1)); y++)
                for (var x = Math.Max(0, R(x0)); x <= Math.Min(w - 1, R(x1)); x++)
                    if (blank[y * w + x]) points.Add((x, y));
            return points;
        }

        bool Near(bool[] mask, int x, int y, int radius)
        {
            for (var j = Math.Max(0, y - radius); j <= Math.Min(h - 1, y + radius); j++)
                for (var i = Math.Max(0, x - radius); i <= Math.Min(w - 1, x + radius); i++)
                    if (mask[j * w + i]) return true;
            return false;
        }
    }
}

namespace OptikSinav.Omr.Templates;

/// <summary>Bir yuvarlağın okunan doluluğu (şablon koordinatında; test ekranındaki renklendirme için).</summary>
public sealed record BubbleReading(string RegionId, double X, double Y, double Rx, double Ry, double Fill, int Item, int Choice);

public sealed class TemplateReadResult
{
    /// <summary>Soru 1'den şablonun son sorusuna kadar ortak OMR biçimi: A-E, '-' boş, '*' çoklu, '?' belirsiz.</summary>
    public required string Answers { get; init; }
    public string? StudentNumber { get; init; }

    /// <summary>Kitapçık türü (<see cref="OmrReadResult.Booklet"/> ile aynı biçim); şablonda alan yoksa null.</summary>
    public char? Booklet { get; init; }
    public double Confidence { get; init; }
    public byte[]? NameImagePng { get; init; }
    public byte[]? NumberImagePng { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<BubbleReading> Bubbles { get; init; } = [];

    public int AnsweredQuestionCount => Answers.TrimEnd('-').Length;
    public string KeyAnswers => Answers[..AnsweredQuestionCount];
    public string AnswersFor(int questionCount) =>
        questionCount <= Answers.Length ? Answers[..questionCount] : Answers.PadRight(questionCount, '-');
}

/// <summary>
/// Kayıtlı şablona göre okuma:
///  1. Formun yeri ve yönü: 4 dayanak noktasından (köşe işaretleri / kâğıt kenarı / tarama sınırı) ve formun baskısından
///     (<see cref="PrintAligner"/>); yuvarlak düzeninin en iyi oturduğu sonuç seçilir (kâğıt ters/yan çekilmiş olabilir)
///  2. Her alan için küçük kaydırma düzeltmesi (kâğıt kıvrımı, perspektif artığı)
///  3. Denetim: ızgara bir satır/sütun kaymış veya esnemişse okunmaz
///  4. Doluluk: şablonun mürekkep kanalında (renkli baskı ayıklanmış), boş yuvarlağın koyuluğu çıkarılarak
///  5. Sınıflandırma: sistemin optik formuyla aynı kurallar
/// </summary>
public static class TemplateReader
{
    private const double MinStructureScore = 6;

    /// <summary>
    /// Baskıdan hizalamada yeterli puan: form zaten ayırt edici noktalarla tanınmıştır, yuvarlaklar yalnızca doğrular.
    /// Bütün soruları işaretli soluk çıktıda doğru hizalama 2-6 arası, yanlış yerleşim 1'in altında puan alır.
    /// </summary>
    private const double MinPrintedScore = 1.2;

    /// <summary>Tam bir sıra kaymada oran 1 civarındadır; doğru yerleşimde soru numaraları yüzünden soluk baskıda 0,6'yı bulabilir.</summary>
    private const double MaxOutsidePrint = 0.75;

    /// <summary>Doğru yerleşimde, bütün soruları işaretli soluk çıktıda bile sıraların en çok üçte biri gevşek görünür.</summary>
    private const double MaxLooseItems = 0.5;

    /// <summary>Tam doldurulmuş yuvarlağın boş yuvarlaktan ne kadar daha koyu olması beklenir (kâğıt tonunun oranı).</summary>
    private const double MarkTone = 0.35;

    /// <summary>
    /// Şablonun fotoğraftaki yeri. Önce köşelerden (köşe işareti / kâğıt kenarı) denenir, sonra form üzerindeki baskıdan;
    /// basılı yuvarlakların en iyi oturduğu sonuç seçilir. Reach: alanların ayrıca ne kadar kaydırılabileceği (hücre oranı).
    /// Köşeler kaba, baskı ise piksel altı doğrulukta hizalar; geniş arama soluk baskıda yuvarlakların arasındaki boşluğa kaçar.
    /// </summary>
    internal static (Homography H, double Reach) FindPose(OmrTemplate t, GrayImage luma, GrayImage? templateImage)
    {
        var all = t.BubbleRegions.SelectMany(r => r.Bubbles.Select(b => (Region: r, Bubble: b))).ToList();
        var sample = all.Where((_, i) => i % Math.Max(1, all.Count / 400) == 0).ToList();
        // Ortanca: doldurulmuş yuvarlaklar eksi puan alır; ortalama, bütün soruları işaretli soluk bir kâğıdı reddettirirdi.
        double Score(Homography h)
        {
            Mapper map = (x, y) => h.Map(x, y);
            return Median(sample.Select(s => TemplateScoring.RingScore(luma, map, s.Bubble.X, s.Bubble.Y, s.Region.BubbleRx, s.Region.BubbleRy)));
        }

        Homography? pose = null;
        var best = double.MinValue;
        var (required, reach) = (MinStructureScore, 0.4);
        OmrException? cornerError = null;
        try
        {
            var corners = AnchorDetector.Detect(luma, t.Anchor);
            var scores = new double[4];
            var homographies = new Homography?[4];
            for (var k = 0; k < 4; k++)
            {
                var target = Enumerable.Range(0, 4).Select(i => corners[(i - k + 4) % 4]).ToArray();
                try { homographies[k] = Homography.FromPoints(t.Anchors, target); }
                catch (OmrException) { scores[k] = double.MinValue; continue; }
                scores[k] = Score(homographies[k]!);
            }
            var bestK = Array.IndexOf(scores, scores.Max());
            // Düzen simetrikse (ör. ortalanmış bloklar) yönler benzer puan alır: o durumda fotoğrafın olduğu gibi (dik) okunması tercih edilir.
            if (bestK != 0 && scores[0] >= 0.9 * scores[bestK]) bestK = 0;
            pose = homographies[bestK];
            best = scores[bestK];
        }
        catch (OmrException e) { cornerError = e; }

        if (templateImage is not null && PrintAligner.Align(templateImage, luma) is { } print)
        {
            var s = Score(print.H);
            if (s > best) (best, pose, required, reach) = (s, print.H, MinPrintedScore, 0.16);
        }

        if (pose is not null && best >= required) return (pose, reach);
        if (pose is null && cornerError is not null) throw cornerError;
        throw new OmrException("Kâğıt seçilen şablonla eşleştirilemedi. Doğru şablonu seçtiğinizden ve formun düz, gölgesiz ve net göründüğünden emin olun.");
    }

    private static double Median(IEnumerable<double> values)
    {
        var s = values.Order().ToList();
        return s[s.Count / 2];
    }

    /// <summary>
    /// Izgara fotoğrafta tam bir satır/sütun kaymış mı? Öyleyse yuvarlaklar yine basılı yuvarlakların üzerine düşer ama her
    /// cevap yanlış okunur. Belirtisi: boş formda ızgaranın hemen dışı boşken (<paramref name="template"/>) fotoğrafta orada
    /// basılı bir sıra durur. Boş formun görüntüsü yoksa öbür uçtaki sıranın boşlukta kalmasına bakılır.
    /// </summary>
    internal static bool IsShiftedByOne(TemplateRegion r, GrayImage luma, Mapper map, GrayImage? template = null) =>
        OutsidePrint(r, luma, map, template) > MaxOutsidePrint;

    /// <summary>
    /// Yuvarlaklara oturmayan soru/hane sıralarının oranı. Uca doğru esneyip bir sıra kaymış yerleşimde aradaki sıralar
    /// boşluğa düşer. Sıradaki yuvarlakların ortancası alınır ki işaretli olanlar yanıltmasın.
    /// </summary>
    internal static double LooseItems(TemplateRegion r, GrayImage luma, Mapper map)
    {
        var items = r.Bubbles.GroupBy(b => b.Item)
            .Select(g => Median(g.Select(b => TemplateScoring.RingScore(luma, map, b.X, b.Y, r.BubbleRx, r.BubbleRy)))).ToList();
        var typical = Median(items);
        return typical <= 0 ? 1 : items.Count(v => v < 0.25 * typical) / (double)items.Count;
    }

    /// <summary>Izgaranın boş olması gereken dış kenarındaki baskının, ızgaranın içindekine oranı (en kuşkulu kenar).</summary>
    internal static double OutsidePrint(TemplateRegion r, GrayImage luma, Mapper map, GrayImage? template)
    {
        double worst = 0;
        if (r.Bubbles.Count != r.Rows * r.Columns) return 0;
        // Prepare yuvarlakları satır satır yazar.
        TemplateBubble At(int row, int col) => r.Bubbles[row * r.Columns + col];
        double Line(bool isRow, int at, int step, bool onTemplate = false)
        {
            var values = Enumerable.Range(0, isRow ? r.Columns : r.Rows).Select(i =>
            {
                var b = isRow ? At(at, i) : At(i, at);
                double x = b.X, y = b.Y;
                if (step != 0) // ucun bir sıra dışı: komşu sırayla arasındaki aralık kadar ötesi
                {
                    var inner = isRow ? At(at - step, i) : At(i, at - step);
                    x += b.X - inner.X; y += b.Y - inner.Y;
                }
                return onTemplate
                    ? TemplateScoring.RingScore(template!, (u, v) => (u, v), x, y, r.BubbleRx, r.BubbleRy)
                    : TemplateScoring.RingScore(luma, map, x, y, r.BubbleRx, r.BubbleRy);
            });
            return Median(values);
        }
        foreach (var isRow in new[] { true, false })
        {
            var n = isRow ? r.Rows : r.Columns;
            if (n < 3) continue;
            var typical = Median(Enumerable.Range(0, n).Select(i => Line(isRow, i, 0)));
            if (typical <= 0) continue;
            var printed = template is null ? 0 : Median(Enumerable.Range(0, n).Select(i => Line(isRow, i, 0, onTemplate: true)));
            foreach (var (edge, step, opposite) in new[] { (0, -1, n - 1), (n - 1, 1, 0) })
            {
                var blankOutside = template is null
                    ? Line(isRow, opposite, 0) < 0.25 * typical
                    : Line(isRow, edge, step, onTemplate: true) < 0.25 * printed;
                if (blankOutside) worst = Math.Max(worst, Line(isRow, edge, step) / typical);
            }
        }
        return worst;
    }

    /// <param name="templateImage">Şablonun düzleştirilmiş görüntüsü. Verilirse kâğıdın kenarı/köşesi görünmese de form
    /// üzerindeki baskıdan hizalanabilir (bkz. <see cref="PrintAligner"/>).</param>
    public static TemplateReadResult Read(OmrTemplate t, byte[] photo, byte[]? templateImage = null)
    {
        if (!t.IsUsable) throw new OmrException("Şablonda cevap alanı tanımlı değil; önce şablon düzenleyicide alanları işaretleyin.");

        var ch = GrayImage.DecodeChannels(photo);
        var all = t.BubbleRegions.SelectMany(r => r.Bubbles.Select(b => (Region: r, Bubble: b))).ToList();
        var blankForm = templateImage is null ? null : GrayImage.Decode(templateImage);
        var (H, reach) = FindPose(t, ch.Luma, blankForm);

        // --- Alan bazında kaydırma düzeltmesi
        var offsets = new Dictionary<string, (double Dx, double Dy)>();
        foreach (var r in t.BubbleRegions)
        {
            double dx = 0, dy = 0;
            // Kitapçık türünde yalnızca birkaç yuvarlak vardır: hücresi yuvarlaktan çok büyük olabilir (tek sıra), geniş arama
            // komşu baskıya kaçar. Arama yuvarlak boyutuyla sınırlanır, sıra kayması denetimi (3+ sıra ister) uygulanmaz.
            var few = r.Type == RegionType.Booklet;
            double cellW = few ? Math.Min(r.CellW, 3 * r.BubbleRx) : r.CellW, cellH = few ? Math.Min(r.CellH, 3 * r.BubbleRy) : r.CellH;
            foreach (var (span, step) in new[] { (reach, 0.08), (0.08, 0.02) })
            {
                double best = double.MinValue, bdx = dx, bdy = dy;
                for (var ox = -span; ox <= span + 1e-9; ox += step)
                    for (var oy = -span; oy <= span + 1e-9; oy += step)
                    {
                        double cx = dx + ox * cellW, cy = dy + oy * cellH;
                        Mapper map = (x, y) => H.Map(x + cx, y + cy);
                        // İşaretli yuvarlaklar (eksi puan) kaydırmayı etkilemesin.
                        var s = r.Bubbles.Average(b => Math.Max(0, TemplateScoring.RingScore(ch.Luma, map, b.X, b.Y, r.BubbleRx, r.BubbleRy)));
                        if (s > best) { best = s; bdx = cx; bdy = cy; }
                    }
                dx = bdx; dy = bdy;
            }
            offsets[r.Id] = (dx, dy);
            if (few) continue;
            // Yanlış yerleşim sessizce yanlış cevap üretir; kuşkuda kalınca okumak yerine yeni fotoğraf istenir.
            Mapper pose = (x, y) => H.Map(x, y), shifted = (x, y) => H.Map(x + dx, y + dy);
            if (IsShiftedByOne(r, ch.Luma, pose, blankForm) || IsShiftedByOne(r, ch.Luma, shifted, blankForm) || LooseItems(r, ch.Luma, shifted) > MaxLooseItems)
                throw new OmrException("Form şablona doğru hizalanamadı. Kâğıdın tamamı görünecek şekilde, düz ve iyi ışıkta yeniden çekin.");
        }

        // --- Doluluk (mürekkep kanalı, uyarlamalı eşik)
        var ink = ch.Get(t.Ink);
        var center = H.Map(t.Width / 2.0, t.Height / 2.0);
        var unit = H.Map(t.Width / 2.0 + 1, t.Height / 2.0);
        var pxPerUnit = Math.Sqrt((unit.X - center.X) * (unit.X - center.X) + (unit.Y - center.Y) * (unit.Y - center.Y));
        var dark = ink.AdaptiveThreshold(TemplateBuilder.InkWindow(t, pxPerUnit));

        var readings = new List<BubbleReading>(all.Count);
        var emptyLimits = new Dictionary<string, double>();
        foreach (var r in t.BubbleRegions)
        {
            var (dx, dy) = offsets[r.Id];
            Mapper map = (x, y) => H.Map(x + dx, y + dy);
            var raw = r.Bubbles.Select(b => (Bubble: b,
                Fill: TemplateScoring.FillFraction(dark, ink.Width, ink.Height, map, b.X, b.Y, r.BubbleRx, r.BubbleRy),
                Tone: TemplateScoring.Darkness(ink, map, b.X, b.Y, r.BubbleRx, r.BubbleRy))).ToList();

            // Boş yuvarlak bu fotoğrafta nasıl görünüyor? Basılı harfin koyuluğu çözünürlüğe, ışığa ve kâğıda (fotokopi)
            // göre değişir; aynı şıkkın yuvarlaklarının çoğu boş olduğundan ortancası bunu verir. Az soruluk alanda veya
            // çoğunluğu işaretli şıkta boş formdan ölçülen değer kullanılır.
            var blank = raw.GroupBy(x => x.Bubble.Choice).ToDictionary(g => g.Key, g =>
            {
                var fill = Median(g.Select(x => x.Fill));
                return g.Count() >= 8 && fill < 0.6 ? (Fill: (double?)fill, Tone: Median(g.Select(x => x.Tone))) : (null, 0.15);
            });

            double noise = 0;
            var blanks = 0;
            foreach (var (b, f, tone) in raw)
            {
                var level = blank[b.Choice];
                var zero = level.Fill ?? b.BlankFill;
                var byArea = zero >= 0.95 ? 0 : (f - zero) / (1 - zero);
                // Parlama altında kalan işaret eşiği kısmen aşar ama yuvarlağın bütünü yine de belirgin koyudur. Alan ölçümü
                // hiç desteklemiyorsa koyuluk işaret değil, kâğıda düşen bir gölgenin kenarıdır.
                var byTone = level.Fill is null ? 0 : (tone - level.Tone) / MarkTone;
                var fill = Math.Max(byArea, Math.Min(byTone, 2.5 * byArea));
                if (fill < 0.4) { noise += fill * fill; blanks++; }
                readings.Add(new BubbleReading(r.Id, b.X + dx, b.Y + dy, r.BubbleRx, r.BubbleRy, Math.Round(Math.Clamp(fill, 0, 1), 3), b.Item, b.Choice));
            }
            // Harf baskısının oynaklığı kadar pay: boş yuvarlaklar "belirsiz" sayılmasın, gerçek silik işaretler yakalansın.
            emptyLimits[r.Id] = Math.Clamp(blanks < 20 ? 0 : 4 * Math.Sqrt(noise / blanks), MarkClassifier.EmptyThreshold, 0.35);
        }

        // --- Cevaplar
        var questionCount = t.QuestionCount;
        var answers = Enumerable.Repeat('-', questionCount).ToArray();
        var margins = new List<double>();
        var regionById = t.Regions.ToDictionary(r => r.Id);
        foreach (var group in readings.Where(x => regionById[x.RegionId].Type == RegionType.Answers).GroupBy(x => (x.RegionId, x.Item)))
        {
            var r = regionById[group.Key.RegionId];
            var fills = Enumerable.Range(0, r.ChoiceCount).Select(c => group.FirstOrDefault(x => x.Choice == c)?.Fill ?? 0).ToList();
            var (mark, margin) = MarkClassifier.Classify(fills, emptyLimits[r.Id]);
            var q = group.Key.Item;
            if (q < 1 || q > questionCount) continue;
            answers[q - 1] = mark >= 0 ? r.Options[mark] : (char)(-mark);
            margins.Add(margin);
        }

        // --- Öğrenci numarası
        string? number = null;
        var warnings = new List<string>();
        var numberRegion = t.Regions.FirstOrDefault(r => r.Type == RegionType.StudentNumber && r.Bubbles.Count > 0);
        if (numberRegion is not null)
        {
            var digits = new char?[numberRegion.ItemCount];
            foreach (var group in readings.Where(x => x.RegionId == numberRegion.Id).GroupBy(x => x.Item))
            {
                var fills = Enumerable.Range(0, 10).Select(d => group.FirstOrDefault(x => x.Choice == d)?.Fill ?? 0).ToList();
                var (mark, _) = MarkClassifier.Classify(fills, emptyLimits[numberRegion.Id]);
                if (group.Key >= 0 && group.Key < digits.Length)
                    digits[group.Key] = mark >= 0 ? (char)('0' + mark) : mark == -'-' ? null : '?';
            }
            number = MarkClassifier.BuildNumber(digits);
            if (number is null) warnings.Add("Öğrenci numarası işaretlenmemiş.");
            else if (number.Contains('?')) warnings.Add("Öğrenci numarasının bazı haneleri okunamadı.");
        }

        // --- Kitapçık türü
        char? booklet = null;
        if (t.Regions.FirstOrDefault(r => r.Type == RegionType.Booklet && r.Bubbles.Count > 0) is { } bookletRegion)
        {
            var fills = readings.Where(x => x.RegionId == bookletRegion.Id).OrderBy(x => x.Choice).Select(x => x.Fill).ToList();
            var (mark, _) = MarkClassifier.Classify(fills, emptyLimits[bookletRegion.Id]);
            booklet = mark >= 0 ? bookletRegion.Options[mark] : (char)(-mark);
        }

        var unclear = answers.Count(c => c == '?');
        if (unclear > Math.Max(5, questionCount * 0.3))
            throw new OmrException("Form şablona doğru hizalanamadı. Kâğıdın tamamı görünecek şekilde, düz ve iyi ışıkta yeniden çekin.");
        if (unclear > 0) warnings.Add($"{unclear} soruda belirsiz işaret.");

        // --- Ad-soyad ve numara alanlarının kırpıntıları (insan kontrolü / OCR için)
        byte[]? Crop(TemplateRegion? region)
        {
            if (region is null) return null;
            var scale = Math.Clamp(700 / Math.Max(region.W, 1), 1, 2.5);
            int w = Math.Max(1, (int)(region.W * scale)), hgt = Math.Max(1, (int)(region.H * scale));
            var pixels = new byte[w * hgt];
            for (var v = 0; v < hgt; v++)
                for (var u = 0; u < w; u++)
                {
                    var (x, y) = H.Map(region.X + (u + 0.5) / scale, region.Y + (v + 0.5) / scale);
                    pixels[v * w + u] = ch.Luma.SampleBilinear(x, y);
                }
            return GrayImage.EncodePng(w, hgt, pixels);
        }

        return new TemplateReadResult
        {
            Answers = new string(answers),
            StudentNumber = number,
            Booklet = booklet,
            Confidence = Math.Round(margins.Count == 0 ? 0 : Math.Clamp(margins.Min(), 0, 1), 3),
            NameImagePng = Crop(t.Regions.FirstOrDefault(r => r.Type == RegionType.Name)),
            NumberImagePng = Crop(numberRegion),
            Warnings = warnings,
            Bubbles = readings
        };
    }
}

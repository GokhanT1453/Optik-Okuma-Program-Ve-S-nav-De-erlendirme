using OptikSinav.Omr;
using OptikSinav.Omr.PhotoPaper;
using OptikSinav.BLL.Freeform;
using SkiaSharp;

namespace OptikSinav.Tests;

/// <summary>
/// Kamerayla kaydedilen soru kâğıdı: boş kâğıdın fotoğrafından şıkların bulunması ve öğrenci kâğıdının baskısından tanınıp
/// okunması. Kâğıtta karekod, köşe işareti veya özel çıktı yoktur.
/// </summary>
public class PhotoPaperTests
{
    private static readonly Lazy<PhotoPage[]> Registered = new(() => [.. new[] { CameraExam.Times, CameraExam.TwoColumns }.Select(s => Register(s).Page)]);

    private static (byte[] Jpeg, PhotoPage Page, IReadOnlyList<FoundQuestion> Questions) Register(CameraExam.Style style, float rotate = 3, int quarterTurns = 0)
    {
        var (page, _) = CameraExam.Draw(style);
        using (page) return PhotoPage.Register(ImageTools.ToJpeg(PhotoSim.Photograph(page, rotate, quarterTurns: quarterTurns), 2400), style.Options);
    }

    [Theory]
    [InlineData("Times", 0)]
    [InlineData("TwoColumns", 0)]
    [InlineData("Small", 0)]
    [InlineData("LowerCase", 0)]
    [InlineData("Dots", 0)]
    [InlineData("Arial", 2)] // baş aşağı çekilmiş
    public void Questions_are_found_on_the_photo_of_the_blank_paper(string name, int quarterTurns)
    {
        var style = (CameraExam.Style)typeof(CameraExam).GetField(name)!.GetValue(null)!;
        var (drawn, options) = CameraExam.Draw(style);
        drawn.Dispose();

        var (_, page, questions) = Register(style, quarterTurns: quarterTurns);

        Assert.Equal(options.Max(o => o.Question) + 1, questions.Count);
        Assert.All(questions, q => Assert.Equal("ABCDE"[..style.Options], string.Concat(q.Options.Select(o => o.Letter))));
        Assert.InRange(page.Width, 206, 214);
        // Sıra ve yer: n. sorunun şıkkı gerçekten n. sorunun şıkkının üzerinde
        foreach (var o in options)
        {
            var found = questions[o.Question].Options[o.Letter - 'A'].Box;
            Assert.True(Math.Abs(found.X - o.Box.X) < 3 && Math.Abs(found.Y - o.Box.Y) < 3, $"{o.Question + 1}{o.Letter}: {found} / {o.Box}");
        }
        // Dokunarak ekleme: harfin üstüne dokununca aynı kutu bulunur, boş yerde bulunmaz
        var first = questions[0].Options[1].Box;
        Assert.True(page.Snap(first.X + first.Width / 2, first.Y + first.Height / 2) is { } snapped && Math.Abs(snapped.X - first.X) < 1);
        Assert.Null(page.Snap(5, 290));
    }

    [Theory]
    [InlineData("TwoColumns", "{0}.", "1 3 5 7 9 11 2 4 6 8 10 12")] // sorular soldan sağa: 1 | 2, 3 | 4…
    [InlineData("Small", "{0})", "8 9 10 11 12 13 14 15 16 17 18 19 20 21")]
    [InlineData("Times", "{0}-", "7 3 5 1 8 2 6 4 9")]                // komşusundan tahmin edilemeyen sıra
    [InlineData("Dots", "Soru {0}:", "21 22 23 24 25 26 27 28")]
    [InlineData("LowerCase", "{0}.", "1 2 0 4 5 6 7 8")]              // 3. sorunun numarası basılmamış
    public void Question_numbers_are_read_from_the_printed_digits(string name, string format, string numbers)
    {
        // Başlık iki sütunun arasından geçer: sütunların ayrılmasını engellememeli
        var printed = numbers.Split(' ').Select(int.Parse).ToArray();
        var style = (CameraExam.Style)typeof(CameraExam).GetField(name)!.GetValue(null)! with { Title = "Bilgisayar Programcılığı Bölümü Vize Sınavı", Number = format, Numbers = printed };
        var starts = CameraExam.Draw(style).Options.Where(o => o.Letter == 'A').ToList();

        var (_, page, questions) = Register(style);

        Assert.Equal(starts.Count, questions.Count);
        for (var i = 0; i < starts.Count; i++)
        {
            var (first, expected) = (questions[i].Options[0].Box, printed.ElementAtOrDefault(i));
            Assert.True(Math.Abs(first.X - starts[i].Box.X) < 3 && Math.Abs(first.Y - starts[i].Box.Y) < 3, $"{i}: {first}");
            Assert.Equal(expected == 0 ? null : expected, questions[i].Number);
            if (expected > 0) Assert.Equal(expected, page.NumbersAbove(first)[0]); // elle eklenen sorunun numarası da aynı yerden okunur
        }
    }

    [Theory]
    [InlineData("1:1 1:2 1:3 2:4 2:5", "1 2 3 4 5")]
    [InlineData("1:1 1:3 1:5 1:2 1:4 1:6", "1 2 3 4 5 6")]     // iki sütunda soldan sağa
    [InlineData("1:5 1:6 2:1 2:2 2:3 2:4", "1 2 3 4 5 6")]     // sayfalar ters sırada çekilmiş
    [InlineData("1:1 1:- 1:3 2:- 2:5 2:6", "1 - 3 - 5 6")]     // okunamayan, bir öncekinin ardında kalır
    [InlineData("1:1 1:2 1:8 1:4 2:5 2:6 2:7 2:8", "1 2 8 4 5 6 7 8")] // 3 yerine 8 okunmuş: iki 8 de yerinde kalır
    [InlineData("1:1 1:2 1:3 2:1 2:2 2:3", "1 2 3 1 2 3")]     // B bölümünde numara yeniden 1'den başlıyor
    [InlineData("1:- 1:- 2:-", "- - -")]
    public void Questions_are_ordered_by_their_printed_numbers(string questions, string expected)
    {
        var map = new FreeformMap
        {
            Questions = [.. questions.Split(' ').Select(q => q.Split(':')).Select((q, i) => new FreeformQuestion
            {
                Number = i, Printed = q[1] == "-" ? null : int.Parse(q[1]), Options = [new FreeformOption { Letter = 'A', Page = int.Parse(q[0]) }]
            })]
        };
        map.SortByPrintedNumber();
        Assert.Equal(expected, string.Join(' ', map.Questions.Select(q => q.Printed?.ToString() ?? "-")));
        foreach (var same in map.Questions.GroupBy(q => q.Printed)) Assert.Equal(same.OrderBy(q => q.Number), same); // eşitlerin sırası bozulmaz
    }

    [Theory]
    [InlineData(0, -4, 0.00008f, true, 0, 0)]   // eğik ve gölgeli
    [InlineData(1, 2, 0, false, 3, 0)]          // kıvrık kâğıt
    [InlineData(0, 1, 0, false, 0, 1)]          // yan çekilmiş
    [InlineData(1, -2, 0, true, 0, 2)]          // baş aşağı
    public void Marks_are_read_by_comparing_with_the_registered_paper(int index, float rotate, float perspective, bool shadow, float curl, int quarterTurns)
    {
        var style = index == 0 ? CameraExam.Times : CameraExam.TwoColumns;
        var pages = Registered.Value;
        var questions = pages[index].FindQuestions(5);
        var answers = CameraExam.RandomAnswers(questions.Count, 5, seed: 7 + index);

        var (sheet, _) = CameraExam.Draw(style, answers, hand: 3 + index);
        using var bent = curl > 0 ? CameraExam.Curl(sheet, curl) : sheet;
        var photo = ImageTools.ToJpeg(PhotoSim.Photograph(bent, rotate, perspective, shadow, quarterTurns, scale: 1.05f), 2400);

        var match = PhotoPaperReader.Match(photo, pages);
        Assert.Equal(index, match?.Page);
        var boxes = questions.SelectMany((q, n) => q.Options.Select(o => new OptionBox(n, o.Letter, index + 1, o.Box))).ToList();
        Assert.Equal(answers, PhotoPaperReader.ReadAnswers(pages, [match!], boxes, questions.Count).Answers);
    }

    [Fact]
    public void Paper_of_another_exam_is_not_recognised()
    {
        var (sheet, _) = CameraExam.Draw(CameraExam.Arial, "ABCDE");
        using (sheet) Assert.Null(PhotoPaperReader.Match(ImageTools.ToJpeg(PhotoSim.Photograph(sheet, 2), 2400), Registered.Value));
    }

    [Theory]
    [InlineData("Times")]
    [InlineData("TwoColumns")]
    public void Another_exam_printed_in_the_same_layout_is_not_recognised(string name)
    {
        // Başlık, soru numaraları ve şık harfleri aynı yerde; yalnızca kelimeler farklı (aynı öğretmenin öteki sınavı)
        var style = (CameraExam.Style)typeof(CameraExam).GetField(name)!.GetValue(null)!;
        var page = Register(style with { Text = 1 }).Page;
        byte[] Photo(int text)
        {
            var (sheet, _) = CameraExam.Draw(style with { Text = text }, "ABCDEABC", hand: 4);
            using (sheet) return ImageTools.ToJpeg(PhotoSim.Photograph(sheet, -2, shadow: true, scale: 1.05f), 2400);
        }
        Assert.NotNull(PhotoPaperReader.Match(Photo(1), [page]));
        Assert.Null(PhotoPaperReader.Match(Photo(2), [page]));
    }

    // ------------------------------------------------------------------ Toplu okutmada kâğıtlara ayırma

    private static string Groups(int[] pages, int count, bool reversed = false) =>
        string.Join(" | ", PageSequence.Arrange(pages, count, reversed).Select(g => string.Join(",", g.Items) + (g.Error is null ? "" : "!")));

    [Fact]
    public void Photos_are_split_into_papers_only_when_pages_follow_each_other()
    {
        Assert.Equal("0,1 | 2,3", Groups([1, 2, 1, 2], 2));
        Assert.Equal("0,1 | 2! | 3,4", Groups([1, 2, 1, 1, 2], 2));       // ikinci öğrencinin 2. sayfası eksik: sonraki öğrenciden alınmaz
        Assert.Equal("0,1 | 2! | 3,4", Groups([1, 2, 2, 1, 2], 2));       // 1. sayfası eksik
        Assert.Equal("0,1! | 2,3", Groups([1, 0, 1, 2], 2));              // tanınmayan sayfa yerini tutar
        Assert.Equal("0! | 1,2", Groups([0, 1, 2], 2));
        Assert.Equal("0! | 1! | 2,3,4", Groups([1, 3, 1, 2, 3], 3));      // 2. sayfa atlanmış
        Assert.Equal("0 | 1 | 2!", Groups([1, 1, 0], 1));
        Assert.Contains("Eksik sayfa: 2", PageSequence.Arrange([1, 1, 2], 2)[0].Error);
    }

    [Fact]
    public void Reversed_scans_are_split_only_when_the_user_says_so()
    {
        int[] pages = [2, 1, 2, 1]; // tarayıcı son sayfadan başlamış
        Assert.Contains("!", Groups(pages, 2));
        Assert.True(PageSequence.LooksReversed(pages, 2));
        Assert.Equal("1,0 | 3,2", Groups(pages, 2, reversed: true));
        Assert.False(PageSequence.LooksReversed([1, 2, 1, 2], 2));
        Assert.False(PageSequence.LooksReversed([1, 1, 2], 2));
    }
}

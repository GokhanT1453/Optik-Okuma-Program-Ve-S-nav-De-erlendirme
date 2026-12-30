using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;
using OptikSinav.BLL.Analysis;
using OptikSinav.Omr;
using OptikSinav.Omr.Templates;

namespace OptikSinav.Tests;

/// <summary>Kitapçık türü ve soru iptali kuralları; kitapçık işaretinin sistemin formunda ve yabancı formlarda okunması.</summary>
public class BookletTests
{
    private const string Answers = "BDACEABDCECABEDDEBAC";

    [Theory]
    [InlineData("b", 2, 'B')]
    [InlineData(" A ", 2, 'A')]
    [InlineData("C", 2, null)]  // sınavda C yok
    [InlineData("A", 1, null)]  // tek türlü sınavda kitapçık tutulmaz
    [InlineData("AB", 4, null)]
    [InlineData(null, 4, null)]
    public void Booklet_is_accepted_only_if_the_exam_has_it(string? text, int count, char? expected) =>
        Assert.Equal(expected, Booklets.Parse(text, count));

    [Fact]
    public void Question_order_maps_every_booklet_to_the_first()
    {
        var exam = new Exam { BookletCount = 3, QuestionCount = 4 };
        Assert.False(BookletOrder.Of(exam).IsComplete);

        var b = BookletOrder.Parse("3, 1\n2 4", 4, out _)!;
        exam.BookletOrder = BookletOrder.Serialize(new Dictionary<char, int[]> { ['B'] = b });
        var order = BookletOrder.Of(exam);
        Assert.Equal(3, order.ToFirst('B', 1));
        Assert.Equal(4, order.ToFirst('B', 4));
        Assert.Equal(2, order.ToFirst('A', 2));
        Assert.Null(order.ToFirst('C', 1));
        Assert.Null(order.ToFirst('B', 5));
        Assert.False(order.IsComplete); // C girilmedi

        exam.QuestionCount = 5; // anahtar yeniden okutuldu, soru sayısı değişti: eski sıra kullanılmaz
        Assert.Null(BookletOrder.Of(exam).ToFirst('B', 1));
    }

    [Theory]
    [InlineData("1 2 3", "4 numara yazılmalı")]
    [InlineData("1 2 2 4", "birden fazla")]
    [InlineData("1 2 3 9", "geçerli bir soru numarası değil")]
    [InlineData("1 x 3 4", "geçerli bir soru numarası değil")]
    public void Wrong_question_order_is_explained(string text, string message)
    {
        Assert.Null(BookletOrder.Parse(text, 4, out var error));
        Assert.Contains(message, error);
    }

    private static ScoreResult Score(string key, string answers, ScoringMethod method, CancelRule rule, params int[] cancelled)
    {
        // "Puanı dağıt" kuralında iptal edilen sorunun puanı önceden diğer sorulara paylaştırılmıştır.
        var shares = ScoringEngine.DistributePoints(100, rule == CancelRule.PuaniDagit ? key.Length - cancelled.Length : key.Length);
        var next = 0;
        var questions = key.Select((c, i) => cancelled.Contains(i + 1)
            ? new QuestionKey(i + 1, c, rule == CancelRule.PuaniDagit ? 0 : shares[next++], true)
            : new QuestionKey(i + 1, c, shares[next++])).ToList();
        return ScoringEngine.Evaluate(questions, AnswerSheetParser.Parse(answers, 5).Marks, method, rule);
    }

    [Theory]
    [InlineData("AAAAA")] // doğru
    [InlineData("AABAA")] // yanlış
    [InlineData("AA-AA")] // boş
    [InlineData("AA*AA")] // çoklu
    [InlineData("AA?AA")] // belirsiz işaret iptal edilen soruda önemsizdir
    public void Cancelled_question_gives_the_same_result_whatever_the_student_marked(string answers)
    {
        var all = Score("AAAAA", answers, ScoringMethod.DortYanlisBirDogru, CancelRule.HerkeseDogru, 3);
        Assert.Equal((5, 0, 0, 5d, 100d), (all.Correct, all.Wrong, all.Blank, all.Net, all.Score));

        var shared = Score("AAAAA", answers, ScoringMethod.DortYanlisBirDogru, CancelRule.PuaniDagit, 3);
        Assert.Equal((4, 0, 0, 4d, 100d), (shared.Correct, shared.Wrong, shared.Blank, shared.Net, shared.Score));
        Assert.Equal(AnswerEvaluation.Iptal, shared.Questions[2].Evaluation);
    }

    [Fact]
    public void Cancel_rules_differ_for_a_student_with_mistakes()
    {
        // 5 soru, 3. soru iptal; öğrenci 1. soruyu yanlış yaptı.
        Assert.Equal(80, Score("AAAAA", "BABAA", ScoringMethod.YanlisGoturmez, CancelRule.HerkeseDogru, 3).Score);
        Assert.Equal(75, Score("AAAAA", "BABAA", ScoringMethod.YanlisGoturmez, CancelRule.PuaniDagit, 3).Score);
    }

    [Fact]
    public void Cancelled_questions_are_not_part_of_topic_scores()
    {
        var topics = new Dictionary<int, int> { [1] = 7, [2] = 7, [3] = 7 };
        var score = TopicAnalysis.Score(topics, [(1, AnswerEvaluation.Dogru), (2, AnswerEvaluation.Iptal), (3, AnswerEvaluation.Yanlis)])[7];
        Assert.Equal((2, 1, 1), (score.Questions, score.Correct, score.Wrong));
    }

    // ------------------------------------------------------------------ Okuma: sistemin formu

    [Theory]
    [InlineData('A', 2)]
    [InlineData('B', 2)]
    [InlineData('C', 3)]
    [InlineData('D', 4)]
    public void Booklet_is_read_from_the_form(char booklet, int count)
    {
        var photo = OmrEngineTests.Photo(new FormFill(Answers, "2026014", Booklet: booklet), rotateDegrees: 6, perspective: 0.0001f, shadow: true,
            quality: 70, scale: 0.9f, bookletCount: count);
        var result = OmrEngine.Read(photo, bookletCount: count);
        Assert.Equal(booklet, result.Booklet);
        Assert.Equal(Answers, result.AnswersFor(20));
        Assert.Equal("2026014", result.StudentNumber);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData(null, '-')]
    [InlineData('*', '*')]
    public void Missing_or_double_booklet_mark_is_reported(char? fill, char expected)
    {
        var result = OmrEngine.Read(OmrEngineTests.Photo(new FormFill(Answers, "2026014", Booklet: fill), bookletCount: 4), bookletCount: 4);
        Assert.Equal(expected, result.Booklet);
        Assert.Contains(OmrReadResult.DescribeBooklet(expected)!, result.Warnings);
        Assert.Equal(Answers, result.AnswersFor(20)); // cevaplar etkilenmez
    }

    [Fact]
    public void Exam_with_one_booklet_ignores_the_area()
    {
        var plain = OmrEngine.Read(OmrEngineTests.Photo(new FormFill(Answers, "2026014")));
        Assert.Null(plain.Booklet);
        Assert.Empty(plain.Warnings);

        // Kitapçık ayarından önce basılmış eski form: alan yok, tür okunamadı denir, cevaplar yine okunur
        var old = OmrEngine.Read(OmrEngineTests.Photo(new FormFill(Answers, "2026014")), bookletCount: 2);
        Assert.Equal('-', old.Booklet);
        Assert.Equal(Answers, old.AnswersFor(20));
    }

    // ------------------------------------------------------------------ Okuma: kayıtlı şablon

    public static TheoryData<ForeignForms.Kind, int, string, char> TemplateMarks => new()
    {
        { ForeignForms.Kind.Pink, 4, "A", 'A' },
        { ForeignForms.Kind.Pink, 4, "C", 'C' },
        { ForeignForms.Kind.Pink, 2, "B", 'B' },
        { ForeignForms.Kind.Pink, 4, "", '-' },
        { ForeignForms.Kind.Pink, 4, "AD", '*' },
        { ForeignForms.Kind.Black, 4, "D", 'D' },
        { ForeignForms.Kind.Black, 2, "A", 'A' },
        { ForeignForms.Kind.Black, 4, "", '-' }
    };

    [Theory]
    [MemberData(nameof(TemplateMarks))]
    public void Booklet_is_read_with_a_saved_template(ForeignForms.Kind kind, int booklets, string marked, char expected)
    {
        var template = Templates.GetOrAdd((kind, booklets), key => new Lazy<OmrTemplate>(() =>
        {
            using var blank = ForeignForms.Render(key.Kind, booklet: "", booklets: key.Booklets);
            var created = TemplateBuilder.CreateFromBlank(PhotoSim.Photograph(blank, rotateDegrees: 2, scale: 0.92f));
            ForeignForms.DefineRegions(created.Template, key.Kind, booklets: key.Booklets);
            TemplateBuilder.Prepare(created.Template, created.CanonicalJpeg);
            return OmrTemplate.FromJson(created.Template.ToJson());
        })).Value;
        Assert.True(template.HasBooklet);

        var answers = kind == ForeignForms.Kind.Pink ? "ABCDEEDCBAABCDE-BCDEAEDCB" : "ABCDDCBAABCD-ABDCBADCBACDABD";
        var number = kind == ForeignForms.Kind.Pink ? "20260417" : "904512";
        using var filled = ForeignForms.Render(kind, answers, number, booklet: marked, booklets: booklets);
        var result = TemplateReader.Read(template, PhotoSim.Photograph(filled, rotateDegrees: -5, perspective: 0.00006f, shadow: true, scale: 0.9f));

        Assert.Equal(expected, result.Booklet);
        Assert.Equal(answers, result.AnswersFor(answers.Length));
        Assert.Equal(number, result.StudentNumber);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(ForeignForms.Kind Kind, int Booklets), Lazy<OmrTemplate>> Templates = [];
}
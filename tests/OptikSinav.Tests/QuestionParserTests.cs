using OptikSinav.BLL.WordPapers;

namespace OptikSinav.Tests;

/// <summary>Word'den yapıştırılan yazının sorulara, şıklara ve cevap anahtarına ayrılması.</summary>
public class QuestionParserTests
{
    private static PaperBlock P(string text) => new() { Runs = [new PaperRun { Text = text }] };
    private static PaperBlock P(params PaperRun[] runs) => new() { Runs = [.. runs] };
    private static PaperRun B(string text) => new() { Text = text, Bold = true };
    private static PaperRun T(string text) => new() { Text = text };
    private static PaperBlock Table(params string[][] rows) => new() { Rows = [.. rows.Select(r => r.Select(c => c.Split('\n').Select(P).ToList()).ToList())] };

    private static ParsedPaper Parse(params PaperBlock[] blocks) => QuestionParser.Parse(blocks);
    private static ParsedPaper Parse(string text) => QuestionParser.Parse([.. text.ReplaceLineEndings("\n").Split('\n').Select(P)]);

    private static string Keys(ParsedPaper p) => string.Concat(p.Questions.Select(q => q.Key ?? '-'));
    private static string Stem(PaperQuestion q) => string.Join(" / ", q.Body.Select(b => b.Plain));
    private static string Options(PaperQuestion q) => string.Join(" | ", q.Options.Select(o => o.Text));

    [Fact]
    public void Questions_options_and_key_list_are_separated()
    {
        var p = Parse("""
            1. C# dilinde tam sayı tutan veri tipi hangisidir?
            A) string B) int C) bool D) char E) double
            2. 17 % 5 işleminin sonucu kaçtır?
            A) 1 B) 2 C) 3 D) 4 E) 5
            3. Bir dizinin ilk elemanının indisi kaçtır?
            A) -1 B) 0 C) 1 D) 2 E) 10
            Cevap anahtarı: 1-B 2-B 3-B
            """);

        Assert.Equal(3, p.Questions.Count);
        Assert.Equal("BBB", Keys(p));
        Assert.Equal("C# dilinde tam sayı tutan veri tipi hangisidir?", Stem(p.Questions[0]));
        Assert.Equal("string | int | bool | char | double", Options(p.Questions[0]));
        Assert.Equal("17 % 5 işleminin sonucu kaçtır?", Stem(p.Questions[1]));
        Assert.Empty(p.Notes);
        Assert.Equal(5, p.OptionCount);
    }

    [Theory]
    [InlineData("1) Soru?\na) bir\nb) iki\nc) üç")]
    [InlineData("1-) Soru?\nA-) bir\nB-) iki\nC-) üç")]
    [InlineData("Soru 1: Soru?\nA. bir\nB. iki\nC. üç")]
    [InlineData("SORU 1\nSoru?\n(A) bir (B) iki (C) üç")]
    [InlineData("1 - Soru?\nA) bir\tB) iki\tC) üç")]
    [InlineData("1. Soru? A) bir B) iki C) üç")]
    [InlineData("1.Soru?\nA)bir B)iki C)üç")]
    [InlineData("1. Soru?\nA) bir     B) iki\nC) üç")]
    [InlineData("1.\nSoru?\nA. bir B. iki C. üç")]
    [InlineData("Soru?\nA) bir B) iki C) üç")]
    public void Common_ways_of_writing_are_understood(string text)
    {
        var q = Assert.Single(Parse(text).Questions);
        Assert.Equal(("Soru?", "bir | iki | üç"), (Stem(q), Options(q)));
    }

    [Theory]
    [InlineData("Cevap anahtarı: 1-B 2-C", "BC")]
    [InlineData("CEVAP ANAHTARI\n1. B\n2. C", "BC")]
    [InlineData("Yanıt Anahtarı\n1) B 2) C", "BC")]
    [InlineData("CEVAPLAR: 1B, 2C", "BC")]
    [InlineData("Doğru cevaplar: 2=c 1=b", "BC")]
    [InlineData("Cevap Anahtarı: BC", "BC")]
    [InlineData("Cevap anahtarı\nBC", "BC")]
    [InlineData("Cevap anahtarı: 1-B", "B-")]
    [InlineData("Cevap anahtarı: 1-B 2-E", "B-")] // 2. soruda E şıkkı yok
    public void Key_lists_are_understood(string key, string expected) =>
        Assert.Equal(expected, Keys(Parse("1. Bir?\nA) x B) y C) z\n2. İki?\nA) x B) y C) z\n" + key)));

    [Fact]
    public void Key_table_and_single_answers_are_understood()
    {
        const string text = "1. Bir?\nA) x B) y C) z\n2. İki?\nA) x B) y C) z";
        var blocks = text.Split('\n').Select(P).ToList();
        Assert.Equal("CA", Keys(Parse([.. blocks, P("Cevap Anahtarı"), Table(["Soru", "1", "2"], ["Cevap", "C", "A"])])));
        Assert.Equal("CA", Keys(Parse([.. blocks, P("Cevap Anahtarı"), Table(["No", "Cevap"], ["1", "C"], ["2", "A"])])));
        Assert.Equal("CA", Keys(Parse("1. Bir?\nA) x B) y C) z\nCevap: C\n2. İki?\nA) x B) y C) z\nDoğru cevap: A")));
        Assert.Equal("C-", Keys(Parse("1. Bir?\nA) x B) y C) z\nCevap C\n2. İki?\nA) x B) y C) z")));
    }

    [Fact]
    public void Single_emphasized_option_is_the_answer_and_is_printed_plain()
    {
        var p = Parse(
            P("1. Başkent?"), P("A) İzmir"), P(T("B) "), B("Ankara")), P("C) Bursa"),
            P("2. Hepsi kalın"), P(B("A) x")), P(B("B) y")), P(B("C) z")),
            P("3. Renkli"), P("A) x"), P(new PaperRun { Text = "B) y", Marked = true }), P("C) z"),
            P("4. İçinde kalın kelime"), P("A) x"), P(T("B) y "), B("z")), P("C) z"));

        Assert.Equal("B-B-", Keys(p));
        Assert.DoesNotContain(p.Questions[0].Options.SelectMany(o => o.Runs), r => r.Bold);
        Assert.All(p.Questions[1].Options.SelectMany(o => o.Runs), r => Assert.True(r.Bold)); // hepsi kalınsa biçim korunur
        Assert.Contains(p.Questions[3].Options[1].Runs, r => r.Bold);
        Assert.Contains("kâğıda düz basılır", Assert.Single(p.Notes).Text);
        // Anahtar listesi varsa o esastır
        Assert.Equal("A", Keys(Parse(P("1. Başkent?"), P("A) İzmir"), P(B("B) Ankara")), P("Cevap anahtarı: 1-A"))));
    }

    [Fact]
    public void Statements_inside_a_question_are_not_new_questions()
    {
        var p = Parse("""
            1. Hangileri doğrudur?
            1. Bir çift değildir.
            2. İki asaldır.
            3. Üç tektir.
            A) Yalnız 1 B) 1 ve 2 C) 1, 2 ve 3
            2. Aşağıdakilerden hangisi?
            I. birinci
            II. ikinci
            A) I B) II
            3. Kütle kaçtır?
            3.5 kg un ile 1.5 kg şeker karıştırılıyor.
            A) 4 B) 5
            """);

        Assert.Equal(3, p.Questions.Count);
        Assert.Equal("Hangileri doğrudur? / 1. Bir çift değildir. / 2. İki asaldır. / 3. Üç tektir.", Stem(p.Questions[0]));
        Assert.Equal("Yalnız 1 | 1 ve 2 | 1, 2 ve 3", Options(p.Questions[0]));
        Assert.Equal("Aşağıdakilerden hangisi? / I. birinci / II. ikinci", Stem(p.Questions[1]));
        Assert.Contains("3.5 kg un", Stem(p.Questions[2]));
        Assert.Empty(p.Notes);
    }

    [Fact]
    public void Letters_inside_the_text_do_not_split_options()
    {
        var p = Parse("1. f(x) için?\nA) f(B) = C B) C vitamini C) A ve B D) (A) kümesi\n2. Başka?\nB. Pascal bunu buldu.\nA) evet B) hayır");
        Assert.Equal("f(B) = C | C vitamini | A ve B | (A) kümesi", Options(p.Questions[0]));
        Assert.Equal("Başka? / B. Pascal bunu buldu.", Stem(p.Questions[1]));
    }

    [Fact]
    public void Unnumbered_questions_and_texts_between_questions_are_kept_in_place()
    {
        var p = Parse("""
            VİZE SINAVI

            Birinci soru?
            A) x
            B) y
            ikinci soru küçük harfle?
            A) x
            B) y

            Üçüncü soru?
            A) x
            B) y
            Başarılar dilerim
            """);
        Assert.Equal(["Birinci soru?", "ikinci soru küçük harfle?", "Üçüncü soru?"], p.Questions.Select(Stem));
        Assert.All(p.Questions, q => Assert.Equal("x | y", Options(q)));
        Assert.Equal(["İlk sorudan önceki yazı kâğıda basılmaz: “VİZE SINAVI”", "Son sorudan sonraki yazı kâğıda basılmaz: “Başarılar dilerim”"], p.Notes.Select(n => n.Text));

        p = Parse("SINAV\n1-2. soruları aşağıdaki parçaya göre cevaplayın.\nBir varmış bir yokmuş.\n1. Ne varmış?\nA) x B) y\n2. Ne yokmuş?\nA) x B) y\n\nTabloya bakın.\n3. Kaç?\nA) x B) y");
        Assert.Equal(["1-2. soruları aşağıdaki parçaya göre cevaplayın.", "Bir varmış bir yokmuş."], p.Questions[0].Intro.Select(i => i.Plain));
        Assert.Equal("Tabloya bakın.", Assert.Single(p.Questions[2].Intro).Plain);
        Assert.Contains("“SINAV”", Assert.Single(p.Notes).Text);
    }

    [Fact]
    public void Broken_lines_are_joined()
    {
        var p = Parse("1. Bu soru kopyalanırken\nikiye bölünmüş müdür?\nA) evet bölünmüş\nolabilir\nB) hayır");
        Assert.Equal("Bu soru kopyalanırken ikiye bölünmüş müdür?", Stem(p.Questions[0]));
        Assert.Equal("evet bölünmüş olabilir | hayır", Options(p.Questions[0]));
    }

    [Fact]
    public void Tables_hold_data_options_or_whole_questions()
    {
        var p = Parse(P("1. Tabloya göre toplam?"), Table(["Ay", "Ocak"], ["Satış", "10"]), P("A) 10 B) 20"),
            P("2. Yan yana şıklar?"), Table(["A) bir", "C) üç"], ["B) iki", "D) dört"]),
            P("3. Harfi ayrı hücrede?"), Table(["A)", "bir", "B)", "iki"]));
        Assert.Equal(["Tabloya göre toplam?", "Ay | Ocak | Satış | 10"], p.Questions[0].Body.Select(b => b.Plain));
        Assert.Equal("bir | iki | üç | dört", Options(p.Questions[1]));
        Assert.Equal("bir | iki", Options(p.Questions[2]));

        // İki sütunlu düzen: hücreler satır satır okunur, numaralar esas alınır
        p = Parse(Table(["1. Bir?\nA) x\nB) y", "3. Üç?\nA) x\nB) y"], ["2. İki?\nA) x\nB) y", "4. Dört?\nA) x\nB) y"]), P("Cevap anahtarı: 1-A 2-B 3-A 4-B"));
        Assert.Equal(["Bir?", "İki?", "Üç?", "Dört?"], p.Questions.Select(Stem));
        Assert.Equal("ABAB", Keys(p));
    }

    [Fact]
    public void Problems_are_reported_instead_of_dropping_questions()
    {
        var p = Parse("1. Şıksız soru\n2. Tamam?\nA) x B) y\n3. Açıklayınız.");
        Assert.Equal("Tamam?", Stem(Assert.Single(p.Questions)));
        Assert.Equal([NoteKind.Error, NoteKind.Error], p.Notes.Select(n => n.Kind));
        Assert.Contains("1. sorunun şıkları bulunamadı", p.Notes[0].Text);
        Assert.True(p.HasErrors);

        Assert.Contains("Metni boş şık var: 1. soru", Assert.Single(Parse("1. Boş?\nA) x\nB)\nC) z\n2. Dolu?\nA) x\nB) y").Notes).Text);
        var many = Parse(string.Join("\n", Enumerable.Range(1, 62).Select(i => $"{i}. Soru?\nA) x B) y")));
        Assert.Equal(60, many.Questions.Count);
        Assert.Contains("62 soru var", Assert.Single(many.Notes).Text);
        Assert.Empty(Parse("merhaba").Questions);
        Assert.Empty(Parse().Questions);
    }

    [Fact]
    public void Repeated_numbers_do_not_get_wrong_answers()
    {
        const string text = "1. Bir?\nA) x B) y\n2. İki?\nA) x B) y\n1. Üç?\nA) x B) y\n2. Dört?\nA) x B) y\n";
        Assert.Equal("----", Keys(Parse(text + "Cevap anahtarı: 1-A 2-B")));
        Assert.Equal("ABBA", Keys(Parse(text + "Cevap anahtarı: 1-A 2-B 3-B 4-A")));
    }

    [Fact]
    public void Formatting_and_pictures_stay_with_their_text()
    {
        var picture = new PaperRun { Text = RichText.Picture.ToString(), Image = "a.png", W = 30, H = 20 };
        var p = Parse(P(T("1. H"), new PaperRun { Text = "2", Script = "sub" }, T("O nedir?")), P(picture), P(T("A) "), picture, T("  B) su")));
        var q = Assert.Single(p.Questions);
        Assert.Equal("H2O nedir?", q.Body[0].Plain);
        Assert.Equal("sub", q.Body[0].Text.Runs[1].Script);
        Assert.Equal("a.png", Assert.Single(q.Body[1].Text.Runs).Image);
        Assert.Equal("a.png", Assert.Single(q.Options[0].Runs).Image);
        Assert.Equal("su", q.Options[1].Text);
    }

    [Fact]
    public void Revision_follows_what_is_printed()
    {
        var p = Parse("1. Bir?\nA) x B) y");
        Assert.Matches("^[A-Z2-9]{4}$", p.Revision);
        Assert.Equal(p.Revision, Parse("SINAV\n5) Bir?\nA) x\nB) y\nCevap: B").Revision);       // cevap, numara ve başlık basılmaz
        Assert.NotEqual(p.Revision, Parse("1. Bir?\nA) y B) x").Revision);
        Assert.NotEqual(p.Revision, Parse(P(T("1. "), B("Bir?")), P("A) x B) y")).Revision);
    }

    [Fact]
    public void Content_from_the_browser_is_checked()
    {
        var clean = PaperContent.Clean([
            P(T("a\u200Bb\u00A0c\u0007"), new PaperRun { Text = "x", Image = "yok.png", W = 1, H = 1 }, new PaperRun { Text = "", Image = "var.png", W = double.NaN, H = 9999 }, new PaperRun { Text = "\ud800", Script = "kötü" }),
            new PaperBlock { Rows = [[[Table(["iç", "içe"])]]] }], f => f == "var.png")!;
        Assert.Equal("ab c\uFFFC\uFFFD", new RichText(clean[0].Runs!).Text);
        Assert.Equal((40, 400), (clean[0].Runs![1].W, clean[0].Runs![1].H));
        Assert.Null(clean[0].Runs![2].Script);
        Assert.Equal(2, clean[1].Rows![0][0].Count);
        Assert.Equal(PaperContent.ToJson(clean), PaperContent.ToJson(PaperContent.FromJson(PaperContent.ToJson(clean))));
        Assert.Null(PaperContent.Clean([P(new string('a', 300_001))], _ => true));
    }
}

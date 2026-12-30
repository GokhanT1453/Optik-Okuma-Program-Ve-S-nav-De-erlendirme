using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OptikSinav.Omr;

namespace OptikSinav.BLL.WordPapers;

/// <summary>Yapıştırılan yazıdan ayrılmış bir soru.</summary>
public sealed class PaperQuestion
{
    /// <summary>Yazıdaki numarası; numarasızsa 0. Kâğıtta sorular 1'den başlayarak yeniden numaralanır.</summary>
    public int Original { get; init; }

    /// <summary>Sorudan önce gelen ortak yazı ("Aşağıdaki tabloya göre…" gibi); numaranın üstüne basılır.</summary>
    public List<PaperPiece> Intro { get; init; } = [];
    public List<PaperPiece> Body { get; } = [];
    public List<RichText> Options { get; } = [];

    /// <summary>Yazıdan anlaşılan doğru şık (cevap anahtarı satırı, "Cevap: B" veya tek başına vurgulanmış şık).</summary>
    public char? Key { get; set; }

    internal char? OwnKey { get; set; }
    internal List<PaperRun?> Letters { get; } = [];
    internal int NestedNext { get; set; }

    /// <summary>Sorunun kısa imzası: öğretmenin elle seçtiği şık, araya soru eklense de doğru soruda kalsın.</summary>
    public string Signature => _signature ??= QuestionParser.Sign(string.Concat(
        Body.SelectMany(p => p.Table?.SelectMany(r => r).SelectMany(c => c) ?? [p.Text]).Select(QuestionParser.Mark).Concat(Options.Select(o => "|" + QuestionParser.Mark(o)))), 8);
    private string? _signature;
}

public enum NoteKind { Info, Error }

/// <summary>Ekranda gösterilen açıklama. Hata varken anahtar onaylanamaz.</summary>
public sealed record PaperNote(NoteKind Kind, string Text);

public sealed record ParsedPaper(IReadOnlyList<PaperQuestion> Questions, IReadOnlyList<PaperNote> Notes)
{
    public int OptionCount => Questions.Count == 0 ? 0 : Questions.Max(q => q.Options.Count);
    public bool HasErrors => Notes.Any(n => n.Kind == NoteKind.Error);

    /// <summary>Basılan soruların hali: soru, şık, sıra veya biçim değişirse değişir. QR koda yazılır.</summary>
    public string Revision
    {
        get
        {
            var printed = new StringBuilder();
            void Add(PaperPiece piece)
            {
                foreach (var text in piece.Table?.SelectMany(r => r).SelectMany(c => c) ?? [piece.Text])
                    foreach (var r in text.Runs) printed.Append(r.Text).Append(r.Bold ? 'b' : '.').Append(r.Italic ? 'i' : '.').Append(r.Underline ? 'u' : '.').Append(r.Script).Append(r.Image);
                printed.Append('\n');
            }
            foreach (var q in Questions)
            {
                foreach (var piece in q.Intro.Concat(q.Body)) Add(piece);
                foreach (var option in q.Options) Add(new PaperPiece(option));
            }
            return QuestionParser.Sign(printed.ToString(), 4);
        }
    }
}

/// <summary>
/// Word'den yapıştırılan yazıyı sorulara, şıklara ve cevap anahtarına ayırır.
///  • Soru: "1." "1)" "1-)" "Soru 1:" ile başlar. Numarasız soru, yeni bir "A)" görülünce anlaşılır.
///  • Şık: "A)" "a)" "A." "(A)"; alt alta, aynı satırda yan yana veya tablo hücrelerinde olabilir.
///  • Doğru şık: "Cevap anahtarı: 1-B 2-C", sorunun altında "Cevap: B" veya yalnızca bir şıkkın kalın / altı çizili / renkli yazılması.
/// Kâğıda basılmayan hiçbir yazı sessizce atılmaz; açıklamalarda (<see cref="PaperNote"/>) söylenir.
/// </summary>
public static partial class QuestionParser
{
    public const int MaxQuestions = QuestionSheetLayout.MaxQuestions;
    private const int MaxOptions = QuestionSheetLayout.MaxOptions;

    public static ParsedPaper Parse(IReadOnlyList<PaperBlock> blocks)
    {
        var reading = new Reading();
        foreach (var block in blocks) reading.Add(block);
        return reading.Finish();
    }

    public static string Sign(string text, int length)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return string.Concat(hash.Take(length).Select(b => alphabet[b % alphabet.Length]));
    }

    /// <summary>Yazının boşluksuz ve biçimsiz hali; resimler dosya adlarıyla ayırt edilir.</summary>
    internal static string Mark(RichText text) =>
        string.Concat(text.Runs.Select(r => r.Image is not null ? $"[{r.Image}]" : string.Concat(r.Text.Where(c => !char.IsWhiteSpace(c)))));

    /// <summary>Büyük-küçük harf ve Türkçe harf farkını kaldırır; uzunluk değişmez.</summary>
    private static string Fold(string text) => string.Create(text.Length, text, (to, from) =>
    {
        for (var i = 0; i < from.Length; i++)
            to[i] = from[i] switch
            {
                'I' or 'İ' or 'ı' => 'i', 'Ğ' or 'ğ' => 'g', 'Ş' or 'ş' => 's', 'Ö' or 'ö' => 'o', 'Ü' or 'ü' => 'u', 'Ç' or 'ç' => 'c',
                var c => char.ToLowerInvariant(c)
            };
    });

    // "1." "1)" "1-)" "1 -" "Soru 1" "Soru 1:"
    [GeneratedRegex(@"^(?:(?<word>soru)\s*[:.\-–]?\s*)?(?<no>\d{1,3})\s*(?<mark>[-–.]?\)|[.:\-–])?\s*", RegexOptions.CultureInvariant)]
    private static partial Regex QuestionStart();

    [GeneratedRegex(@"^\(?(?<letter>[A-Ea-e])\s?(?<mark>[-–.]?\)|\.|[-–:](?=\s))\s*", RegexOptions.CultureInvariant)]
    private static partial Regex OptionStart();

    [GeneratedRegex(@"^(?:dogru\s+)?(?:cevap|yanit)(?:lar|lari)?(?<list>\s+anahtari)?(?![a-z])\s*(?<rest>.*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex KeyStart();

    [GeneratedRegex(@"(?<!\d)(?<no>\d{1,3})\s*[-–.):=]{0,2}\s*(?<letter>[A-Ea-e])(?![\p{L}])", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPair();

    [GeneratedRegex(@"^(?:\s*\d{1,3}\s*[-–.):=]{0,2}\s*[A-Ea-e](?!\p{L})\s*[,;|/]?)+\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyKeyPairs();

    [GeneratedRegex(@"^[:=\-–\s]*[A-E](?:[\s,;\-–]*[A-E])*\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyLetters();

    [GeneratedRegex(@"^(?:[:=\-–]\s*\(?(?<letter>[a-e])\)?(?![a-z])|\(?(?<letter>[a-e])\)?\s*$)", RegexOptions.CultureInvariant)]
    private static partial Regex SingleAnswer();

    // "1-3. soruları aşağıdaki parçaya göre…"
    [GeneratedRegex(@"\d+\s*(?:[-–,]|ve|ile)\s*\d+\D{0,14}soru", RegexOptions.CultureInvariant)]
    private static partial Regex SharedText();

    /// <summary>Okuma sırasındaki durum.</summary>
    private sealed class Reading
    {
        private readonly List<PaperQuestion> _questions = [];
        private readonly List<PaperPiece> _before = [];      // ilk sorudan önce
        private readonly Dictionary<int, char> _keys = [];
        private readonly StringBuilder _letters = new();     // numarasız anahtar: "BBCAD"
        private List<PaperPiece> _pending = [];              // iki soru arasındaki yazı: sonraki sorunun girişi
        private int _beforeBlock;                            // _before içinde, son boş satırdan sonraki ilk yazı
        private RichText? _joinedTo;                         // son satır şıkkın devamı sayıldıysa şıkkın önceki hali
        private PaperPiece? _joined;
        private bool _keyMode, _blank;

        private PaperQuestion? Current => _questions.Count > 0 ? _questions[^1] : null;

        public void Add(PaperBlock block)
        {
            if (block.Rows is { } rows) AddTable(rows);
            else AddLine(new RichText(block.Runs ?? []));
        }

        private void AddLine(RichText source)
        {
            var line = source.Trim();
            if (line.IsEmpty)
            {
                _blank = true;
                _beforeBlock = _before.Count;
                return;
            }
            if (!IsKey(line.Text) && !IsQuestion(line) && !IsOption(line)) AddText(new PaperPiece(line));
            _blank = false;
        }

        // ---------------------------------------------------------------- Cevap anahtarı

        private bool IsKey(string text)
        {
            var start = KeyStart().Match(Fold(text));
            var rest = start.Success ? text[start.Groups["rest"].Index..] : text;
            if (start.Success)
            {
                if (SingleAnswer().Match(Fold(rest)) is { Success: true } one && KeyPair().Count(rest) == 0 && !start.Groups["list"].Success && Current is { } question)
                {
                    question.OwnKey = char.ToUpperInvariant(one.Groups["letter"].Value[0]);
                    return true;
                }
                var pairs = AddPairs(rest);
                if (pairs || AddLetters(rest) || start.Groups["list"].Success || rest.Trim(':', ' ', '-').Length == 0) return _keyMode = true;
                return false;
            }
            if (!_keyMode) return false;
            if (OnlyKeyPairs().IsMatch(text)) return AddPairs(text);
            return AddLetters(text) || (_keyMode = false);
        }

        private bool AddPairs(string text)
        {
            var any = false;
            foreach (Match m in KeyPair().Matches(text))
            {
                _keys[int.Parse(m.Groups["no"].Value)] = char.ToUpperInvariant(m.Groups["letter"].Value[0]);
                any = true;
            }
            return any;
        }

        private bool AddLetters(string text)
        {
            if (!OnlyLetters().IsMatch(text)) return false;
            _letters.Append([.. text.Where(char.IsAsciiLetterUpper)]);
            return true;
        }

        /// <summary>Numaralar ve altında (veya yanında) harfler olan tablo.</summary>
        private bool IsKeyTable(List<List<string>> cells)
        {
            var found = new Dictionary<int, char>();
            void Pair(string number, string letter)
            {
                if (int.TryParse(number.Trim(' ', '.', ')'), out var no) && no is > 0 and < 1000 && letter.Trim(' ', '.', ')') is { Length: 1 } l && char.ToUpperInvariant(l[0]) is >= 'A' and <= 'E' and var c) found[no] = c;
            }
            for (var r = 0; r < cells.Count; r++)
                for (var c = 0; c < cells[r].Count; c++)
                {
                    if (r + 1 < cells.Count && c < cells[r + 1].Count) Pair(cells[r][c], cells[r + 1][c]);
                    if (c + 1 < cells[r].Count) Pair(cells[r][c], cells[r][c + 1]);
                    if (_keyMode && OnlyKeyPairs().IsMatch(cells[r][c])) AddPairs(cells[r][c]);
                }
            // Soruyla ilgili bir veri tablosu anahtar sanılmasın: başlık yoksa sayı-harf çiftleri tablonun çoğunu oluşturmalı.
            var filled = cells.Sum(r => r.Count(c => c.Length > 0));
            if (found.Count == 0 || !_keyMode && (found.Count < 4 || found.Count * 2 < filled * 0.7 || Current is null or { Options.Count: 0 })) return false;
            foreach (var (no, letter) in found) _keys[no] = letter;
            return true;
        }

        // ---------------------------------------------------------------- Soru başlangıcı

        private bool IsQuestion(RichText line)
        {
            var folded = Fold(line.Text);
            var m = QuestionStart().Match(folded);
            if (!m.Success || SharedText().Match(folded) is { Success: true, Index: 0 }) return false;
            var named = m.Groups["word"].Success;
            if (!m.Groups["mark"].Success && (!named || m.Length < folded.Length && !char.IsWhiteSpace(folded[m.Length - 1]))) return false; // "Soru 3'te …"

            var number = int.Parse(m.Groups["no"].Value);
            var q = Current;
            var expected = number == (q?.Original ?? 0) + 1;
            var ready = q is null or { Options.Count: > 0 };
            var rest = line.Slice(m.Length).Trim();
            // "3.5 kg", "12:30", "10-15 yaş": sıradaki numara değilse sayının devamıdır.
            var glued = m.Groups["mark"].Value is "." or ":" or "-" or "–" && m.Length < line.Text.Length && char.IsDigit(line.Text[m.Length])
                && m.Groups["mark"].Index + 1 == m.Length;
            if (!named && glued && !(expected && ready)) return false;
            if (!named && rest.IsEmpty && !expected) return false;

            if (!named && q is { Options.Count: 0 })
            {
                // Sorunun içindeki numaralı öncüller (1. … 2. … 3. …) yeni soru değildir.
                if (number == q.NestedNext) { q.NestedNext++; return false; }
                if (number == 1 && q.Original >= 1) { q.NestedNext = 2; return false; }
                if (!expected) return false;
            }

            Open(number);
            if (!rest.IsEmpty) AddBody(rest);
            return true;
        }

        private PaperQuestion Open(int original)
        {
            if (_questions.Count == 0)
            {
                // Başlık ve açıklamalar basılmaz; "1-3. soruları … göre cevaplayın" gibi ortak yazı ilk soruyla birlikte basılır.
                var shared = _before.FindIndex(p => SharedText().IsMatch(Fold(p.Plain)));
                if (shared >= 0)
                {
                    _pending = _before[shared..];
                    _before.RemoveRange(shared, _before.Count - shared);
                }
            }
            var question = new PaperQuestion { Original = original, Intro = _pending };
            _pending = [];
            _questions.Add(question);
            return question;
        }

        /// <summary>Soru metnine paragraf ekler. Aynı satırda "A) … B) …" varsa oradan sonrası şıklardır.</summary>
        private void AddBody(RichText line)
        {
            var q = Current!;
            if (Next('A', ")").Match(line.Text) is { Success: true } first && Next('B', ")").Match(line.Text, first.Index + first.Length).Success)
            {
                if (first.Index > 0) q.Body.Add(new PaperPiece(line.Slice(0, first.Index).Trim()));
                AddOptions(q, line.Slice(first.Index), first.Length, 'A', ")");
                return;
            }
            // Kopyalanırken satır sonundan bölünmüş cümle birleştirilir.
            if (!_blank && q.Body is [.., { Table: null } last] && last.Text.Text.TrimEnd() is { Length: > 0 } before && !".:;?!".Contains(before[^1]) && char.IsLower(line.Text[0]))
                q.Body[^1] = new PaperPiece(last.Text.Append(line));
            else q.Body.Add(new PaperPiece(line));
        }

        // ---------------------------------------------------------------- Şıklar

        private bool IsOption(RichText line)
        {
            var m = OptionStart().Match(line.Text);
            if (!m.Success) return false;
            var letter = char.ToUpperInvariant(m.Groups["letter"].Value[0]);
            var closed = m.Groups["mark"].Value.EndsWith(')');
            var q = Current;
            if (letter == 'A' && q is not { Options.Count: 0 })
            {
                // Numarasız soru: aradaki yazı sorunun metnidir.
                if (q is not null && _pending.Count == 0 && _joined is not null)
                {
                    q.Options[^1] = _joinedTo!; // küçük harfle başlayan soru, önceki şıkkın devamı sanılmıştı
                    _pending = [_joined];
                }
                var body = q is null ? _before[Math.Min(_beforeBlock, Math.Max(0, _before.Count - 1))..] : _pending;
                if (body.Count == 0) return false;
                if (q is null) _before.RemoveRange(_before.Count - body.Count, body.Count);
                _pending = [];
                q = Open(0);
                q.Body.AddRange(body);
            }
            if (q is null || q.Options.Count == MaxOptions) return false;
            // Harf beklenenle aynı değilse: şıkların ortasındaysa yazım hatasıdır (A B C C), değilse sıradan yazıdır ("B. Pascal …").
            if (letter != 'A' + q.Options.Count && (q.Options.Count == 0 || !closed)) return false;
            AddOptions(q, line, m.Length, m.Groups["letter"].Value[0], m.Groups["mark"].Value);
            return true;
        }

        /// <summary>Şık harfiyle başlayan satırı, içinde sıradaki harfleri arayarak böler.</summary>
        private void AddOptions(PaperQuestion q, RichText line, int markLength, char first, string mark)
        {
            _joined = null;
            var (start, content, letter) = (0, markLength, first);
            while (true)
            {
                var next = q.Options.Count + 1 < MaxOptions ? Next((char)(letter + 1), mark).Match(line.Text, content) : null;
                var end = next is { Success: true } ? next.Index : line.Text.Length;
                q.Letters.Add(line.RunAt(start + (line.Text[start] == '(' ? 1 : 0)));
                q.Options.Add(line.Slice(content, end).Trim());
                if (next is not { Success: true }) return;
                (start, content, letter) = (next.Index, next.Index + next.Length, (char)(letter + 1));
            }
        }

        /// <summary>Satırın ortasındaki şık harfi. "A)5 B)7" kabul edilir; "f(B)" içindeki harf şık sayılmaz.</summary>
        private static Regex Next(char letter, string mark) => mark.EndsWith(')')
            ? new Regex($@"(?<![\p{{L}}(])\(?{letter}\s?[-–.]?\)\s*", RegexOptions.CultureInvariant)
            : new Regex($@"(?<=\s){letter}\s?{Regex.Escape(mark)}(?=\s|$)\s*", RegexOptions.CultureInvariant);

        // ---------------------------------------------------------------- Diğer yazılar ve tablolar

        private void AddText(PaperPiece piece)
        {
            var q = Current;
            if (q is null) _before.Add(piece);
            else if (q.Options.Count == 0)
            {
                if (piece.Table is null) AddBody(piece.Text);
                else q.Body.Add(piece);
            }
            // Şıklardan sonraki yazı: şıkkın devamı (boş kalan şıkkın resmi, bölünmüş cümle) veya sonraki sorudan önceki ortak yazı.
            else if (piece.Table is null && _pending.Count == 0
                     && (q.Options[^1].IsEmpty || !_blank && (q.Options.Count == 1 || char.IsLower(piece.Text.Text[0]))))
            {
                (_joinedTo, _joined) = q.Options[^1].IsEmpty ? (null, null) : (q.Options[^1], piece);
                q.Options[^1] = q.Options[^1].Append(piece.Text);
            }
            else _pending.Add(piece);
        }

        private void AddTable(List<List<List<PaperBlock>>> rows)
        {
            var cells = rows.Select(r => r.Select(c => c.Select(b => new RichText(b.Runs ?? []).Trim()).Where(t => !t.IsEmpty).ToList()).ToList()).ToList();
            var plain = cells.Select(r => r.Select(c => string.Join(" ", c.Select(t => t.Text))).ToList()).ToList();
            var all = cells.SelectMany(r => r).Where(c => c.Count > 0).ToList();
            if (all.Count == 0) return;
            if (IsKeyTable(plain)) return;
            _keyMode = false;

            // Yalnızca sayfayı düzenlemek için kullanılmış tablo: soruların veya şıkların kendisi hücrelerdedir.
            var lines = all.SelectMany(c => c).ToList();
            var questions = lines.Count(t => QuestionStart().Match(Fold(t.Text)).Groups["mark"].Success);
            var letters = all.Select(c => OptionStart().Match(c[0].Text)).Where(m => m.Success).Select(m => char.ToUpperInvariant(m.Groups["letter"].Value[0])).ToList();
            if (letters.Contains('A') && letters.Contains('B'))
            {
                if (questions == 0)
                {
                    // Harf bir hücrede, metni yanındaki hücrede olabilir; hücreler sütun sütun da dizilmiş olabilir.
                    var options = new List<RichText>();
                    foreach (var cell in all)
                        if (OptionStart().IsMatch(cell[0].Text) || options.Count == 0) options.Add(cell.Aggregate((a, b) => a.Append(b)));
                        else options[^1] = options[^1].Append(cell.Aggregate((a, b) => a.Append(b)));
                    foreach (var option in options.OrderBy(o => OptionStart().Match(o.Text) is { Success: true } m ? char.ToUpperInvariant(m.Groups["letter"].Value[0]) : ' ')) AddLine(option);
                }
                else foreach (var line in lines) AddLine(line);
                return;
            }
            if (questions > 0 && lines.Count(t => OptionStart().IsMatch(t.Text)) > 1)
            {
                foreach (var line in lines) AddLine(line);
                return;
            }
            AddText(new PaperPiece(RichText.Empty, cells));
            _blank = false;
        }

        // ---------------------------------------------------------------- Sonuç

        public ParsedPaper Finish()
        {
            var notes = new List<PaperNote>();
            var numbers = _questions.Select(q => q.Original).ToList();
            var unique = numbers.All(n => n > 0) && numbers.Distinct().Count() == numbers.Count;
            // İki sütunlu tabloda hücreler satır satır okunur (1, 11, 2, 12…): yazıdaki numaralar esastır.
            var questions = unique ? _questions.OrderBy(q => q.Original).ToList() : _questions;

            foreach (var q in questions) ReadEmphasis(q, notes);
            for (var i = 0; i < questions.Count; i++)
                questions[i].Key = questions[i].OwnKey ?? FromList(questions, i, unique) ?? questions[i].Key;
            foreach (var q in questions.Where(q => q.Key is { } key && key - 'A' >= q.Options.Count)) q.Key = null;

            var broken = questions.Where(q => q.Options.Count < 2).ToList();
            foreach (var q in broken.Take(5))
                notes.Add(new PaperNote(NoteKind.Error, $"{(q.Original > 0 ? $"{q.Original}. sorunun" : "Bir sorunun")} şıkları bulunamadı, kâğıda eklenmedi: “{Shorten(q.Body.FirstOrDefault()?.Plain)}”. Şıkların başında A) B) olmalı."));
            if (broken.Count > 5) notes.Add(new PaperNote(NoteKind.Error, $"Şıkları bulunamayan {broken.Count - 5} soru daha var."));

            var good = questions.Except(broken).ToList();
            if (good.Count > MaxQuestions)
            {
                notes.Add(new PaperNote(NoteKind.Error, $"{good.Count} soru var; bir kâğıtta en çok {MaxQuestions} soru olabilir. Fazlasını silin veya ikinci bir sınav açın."));
                good = good[..MaxQuestions];
            }
            if (good.Any(q => q.Options.Any(o => o.IsEmpty)))
                notes.Add(new PaperNote(NoteKind.Error, $"Metni boş şık var: {Numbers(good, q => q.Options.Any(o => o.IsEmpty))}. soru."));
            Skipped(_before, "İlk sorudan önceki yazı");
            Skipped(_pending, "Son sorudan sonraki yazı");
            return new ParsedPaper(good, notes);

            void Skipped(List<PaperPiece> pieces, string where)
            {
                if (good.Count > 0 && pieces.Count > 0) notes.Add(new PaperNote(NoteKind.Info, $"{where} kâğıda basılmaz: “{Shorten(string.Join(" ", pieces.Select(p => p.Plain)))}”"));
            }
        }

        private char? FromList(List<PaperQuestion> questions, int index, bool unique)
        {
            if (_letters.Length > 0 && _letters.Length == questions.Count) return _letters[index];
            // Numaralar yineleniyorsa (her bölümde 1'den başlıyorsa) ancak anahtar baştan sona numaralanmışsa sırayla eşleşir.
            if (unique) return _keys.TryGetValue(questions[index].Original, out var own) ? own : null;
            return Enumerable.Range(1, questions.Count).All(_keys.ContainsKey) && _keys.Count == questions.Count ? _keys[index + 1] : null;
        }

        /// <summary>
        /// Yalnızca bir şık kalın, altı çizili veya renkliyse öğretmen doğru cevabı öyle belirtmiştir: cevap sayılır ve kâğıda düz
        /// basılır, yoksa öğrenci cevabı görürdü.
        /// </summary>
        private static void ReadEmphasis(PaperQuestion q, List<PaperNote> notes)
        {
            foreach (var (has, clear) in new (Func<PaperRun, bool>, Func<PaperRun, PaperRun>)[]
                     { (r => r.Marked, r => r with { Marked = false }), (r => r.Underline, r => r with { Underline = false }), (r => r.Bold, r => r with { Bold = false }) })
            {
                var words = q.Options.Select(o => o.Runs.Where(r => r.Image is null && !string.IsNullOrWhiteSpace(r.Text)).ToList()).ToList();
                bool Letter(int i) => q.Letters[i] is { } run && has(run);
                var marked = Enumerable.Range(0, q.Options.Count).Where(i => words[i].Any(has) || Letter(i)).ToList();
                if (q.Options.Count < 2 || marked is not [var only] || !(Letter(only) || words[only].All(has))) continue;
                q.Key ??= (char)('A' + only);
                q.Options[only] = q.Options[only].With(clear);
                if (!notes.Any(n => n.Text == Emphasis)) notes.Add(new PaperNote(NoteKind.Info, Emphasis));
            }
        }

        private const string Emphasis = "Kalın, altı çizili veya renkli yazılmış tek şık doğru cevap sayıldı; öğrenci görmesin diye kâğıda düz basılır.";

        private static string Numbers(List<PaperQuestion> questions, Func<PaperQuestion, bool> which) =>
            string.Join(", ", questions.Select((q, i) => (q, No: i + 1)).Where(x => which(x.q)).Take(10).Select(x => x.No));

        private static string Shorten(string? text)
        {
            var one = string.Join(' ', (text ?? "").Replace(RichText.Picture, ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return one.Length > 70 ? one[..70].TrimEnd() + "…" : one.Length == 0 ? "resim" : one;
        }
    }
}

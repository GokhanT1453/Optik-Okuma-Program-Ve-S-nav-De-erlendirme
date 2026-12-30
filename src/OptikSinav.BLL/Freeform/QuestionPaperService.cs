using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;
using OptikSinav.BLL.Workflow;
using OptikSinav.Omr;
using OptikSinav.Omr.PhotoPaper;
using OptikSinav.DAL;

namespace OptikSinav.BLL.Freeform;

/// <summary>Düzenleyicinin gönderdiği sorular, doğru cevaplar ve isteğe bağlı kimlik alanları (konumlar mm).</summary>
public sealed record PaperEdit(List<EditedQuestion>? Questions, MapArea? NameArea, MapArea? NumberArea);

/// <param name="Options">Şıklar A'dan başlayarak sırayla.</param>
/// <param name="Printed">Kâğıtta basılı numara (okunan veya öğretmenin yazdığı).</param>
public sealed record EditedQuestion(string? Answer, List<MapArea>? Options, int? Printed = null);

/// <summary>Dokunulan harfin kutusu ve o harf sorunun ilk şıkkıysa üstünde basılı soru numarası.</summary>
public sealed record SnappedOption(MapArea? Box, int? Number);

/// <summary>
/// Öğretmenin kendi soru kâğıdının kamerayla kaydedilmesi (Word / PDF gerekmez):
///  1. Boş kâğıdın her sayfası bir kez çekilir; şıklar ve soru numaraları baskıdan okunur (<see cref="PhotoPage"/>).
///     Sorular sayfadaki yerlerine göre değil, kâğıtta basılı numaralarına göre sıralanır.
///  2. Öğretmen soruları denetler, eksiği dokunarak ekler ve doğru şıkları işaretler; bu, cevap anahtarı olur.
///  3. Öğrenci kâğıtları kayıtlı sayfaların baskısından tanınıp okunur (<see cref="PhotoPaperReader"/>).
/// </summary>
public class QuestionPaperService(ApplicationDbContext db, AuditService audit, ScanImageStore images, QuestionPaperStore store, ExamProcessingService processing)
{
    public const int MaxPages = QuestionMapExtractor.MaxPages;

    // ------------------------------------------------------------------ Sayfalar

    public async Task<OperationResult> AddPageAsync(Exam exam, byte[] photo)
    {
        if (exam.SheetType != SheetType.SerbestKagit)
            return OperationResult.Fail("Bu sınav optik form kullanıyor. Soru kâğıdı kaydetmek için sınav bilgilerinde kâğıt türünü 'Serbest sınav kâğıdı' yapın.");
        ExamWorkflow.Apply(exam.Status, ExamAction.TanimiDuzenle);

        if (FreeformService.MapOf(exam) is not { FromCamera: true } map)
        {
            if (FreeformService.MapOf(exam) is not null && await db.AnswerKeys.AnyAsync(k => k.ExamId == exam.Id))
                return OperationResult.Fail("Cevap anahtarı okutulduktan sonra PDF yerine kamerayla kayda geçilemez.");
            map = new FreeformMap();
        }
        if (map.CameraPages.Count >= MaxPages) return OperationResult.Fail($"Bir sınav en fazla {MaxPages} sayfa olabilir.");

        var upright = ImageTools.ToJpeg(photo, 2400); // EXIF silinir, yön düzelir
        if (map.CameraPages.Count > 0
            && PhotoPaperReader.Match(upright, map.CameraPages.Select(p => store.Load(exam.Id, p.File)).ToList()) is { } same)
            return OperationResult.Fail($"Bu fotoğraf {same.Page + 1}. sayfayla aynı görünüyor; ikinci kez eklenmedi. Sayfayı yenilemek istiyorsanız önce eskisini silin.");

        var (jpeg, page, found) = PhotoPage.Register(upright, exam.OptionCount);
        map.CameraPages.Add(new CameraPage { File = await store.SaveAsync(exam.Id, jpeg), Width = page.Width, Height = page.Height });
        AddQuestions(map, map.CameraPages.Count, found);
        audit.Add("SoruKagidiSayfasiEklendi", nameof(Exam), exam.Id, $"{map.CameraPages.Count}. sayfa, {found.Count} soru bulundu");
        await SaveAsync(exam, map);

        return found.Count > 0
            ? OperationResult.Ok($"{map.CameraPages.Count}. sayfada {found.Count} soru bulundu.")
            : OperationResult.Warn($"{map.CameraPages.Count}. sayfada şık bulunamadı. Fotoğraf net değilse sayfayı silip yeniden çekin; netse soruları \"Soru ekle\" ile gösterin.");
    }

    public async Task<OperationResult> RemovePageAsync(Exam exam, int page)
    {
        if (Editable(exam, page) is not { } map) return NoPage;
        var file = map.CameraPages[page - 1].File;
        map.CameraPages.RemoveAt(page - 1);
        map.Questions.RemoveAll(q => q.Options.Any(o => o.Page == page));
        Renumber(map, p => p > page ? p - 1 : p, removed: page);
        audit.Add("SoruKagidiSayfasiSilindi", nameof(Exam), exam.Id, $"{page}. sayfa");
        await SaveAsync(exam, map);
        store.Delete(exam.Id, file);
        return OperationResult.Ok("Sayfa silindi.");
    }

    /// <summary>Sayfayı bir öncekiyle yer değiştirir; soruları da birlikte gider.</summary>
    public async Task<OperationResult> MovePageUpAsync(Exam exam, int page)
    {
        if (page < 2 || Editable(exam, page) is not { } map) return NoPage;
        (map.CameraPages[page - 2], map.CameraPages[page - 1]) = (map.CameraPages[page - 1], map.CameraPages[page - 2]);
        Renumber(map, p => p == page ? page - 1 : p == page - 1 ? page : p);
        map.Questions = [.. map.Questions.OrderBy(q => q.Options[0].Page)]; // kararlı sıralama: sayfa içindeki sıra korunur
        map.SortByPrintedNumber();
        await SaveAsync(exam, map);
        return OperationResult.Ok($"Sayfa öne alındı; artık {page - 1}. sayfa.");
    }

    /// <summary>Yönü yanlış anlaşılmış sayfayı çeyrek tur döndürür ve şıkları yeniden arar.</summary>
    public async Task<OperationResult> RotatePageAsync(Exam exam, int page)
    {
        if (Editable(exam, page) is not { } map) return NoPage;
        var old = map.CameraPages[page - 1];
        var jpeg = ImageTools.Rotate(await File.ReadAllBytesAsync(store.PathOf(exam.Id, old.File)), 1);
        var turned = PhotoPage.Load(jpeg);
        var found = turned.FindQuestions(exam.OptionCount);

        map.CameraPages[page - 1] = new CameraPage { File = await store.SaveAsync(exam.Id, jpeg), Width = turned.Width, Height = turned.Height };
        map.Questions.RemoveAll(q => q.Options.Any(o => o.Page == page));
        if (map.NameArea?.Page == page) map.NameArea = null;
        if (map.NumberArea?.Page == page) map.NumberArea = null;
        AddQuestions(map, page, found);
        await SaveAsync(exam, map);
        store.Delete(exam.Id, old.File);
        return OperationResult.Ok(found.Count > 0
            ? $"Sayfa döndürüldü; {found.Count} soru bulundu."
            : "Sayfa döndürüldü ama soru bulunamadı. Yazılar düz durmuyorsa yeniden döndürün.");
    }

    /// <summary>
    /// Kayıtlı fotoğrafta soruları yeniden arar. Yeri değişmeyen soruların cevapları ve elle eklenmiş, programın bulamadığı
    /// sorular korunur.
    /// </summary>
    public async Task<OperationResult> FindAgainAsync(Exam exam, int page)
    {
        if (Editable(exam, page) is not { } map) return NoPage;
        var found = store.Load(exam.Id, map.CameraPages[page - 1].File).FindQuestions(exam.OptionCount);
        if (found.Count == 0) return OperationResult.Warn("Bu fotoğrafta şık bulunamadı; sorular olduğu gibi bırakıldı.");

        var old = map.Questions.Where(q => q.Options.Any(o => o.Page == page)).ToList();
        map.Questions.RemoveAll(old.Contains);
        AddQuestions(map, page, found);

        static bool Same(FreeformOption a, FreeformOption b) => a.Page == b.Page && Math.Abs(a.X - b.X) < 1.5 && Math.Abs(a.Y - b.Y) < 1.5;
        var fresh = map.Questions.Where(q => q.Options[0].Page == page).ToList();
        foreach (var q in fresh)
            q.Answer = old.FirstOrDefault(o => o.Options.Count == q.Options.Count && o.Options.Zip(q.Options).All(z => Same(z.First, z.Second)))?.Answer;
        var kept = old.Where(q => !q.Options.Any(o => fresh.Any(f => f.Options.Any(n => Same(o, n))))).ToList();
        foreach (var q in kept) // aynı sütunda üstündeki sorunun ardına
        {
            var o = q.Options[0];
            var above = map.Questions.FindLastIndex(n => n.Options[0] is var a && a.Page == page && Math.Abs(a.X - o.X) < 30 && a.Y < o.Y);
            map.Questions.Insert(above >= 0 ? above + 1 : Math.Max(0, map.Questions.FindIndex(n => n.Options[0].Page == page)), q);
        }

        map.SortByPrintedNumber();
        audit.Add("SoruKagidiYenidenArandi", nameof(Exam), exam.Id, $"{page}. sayfa, {found.Count} soru bulundu");
        await SaveAsync(exam, map);
        return OperationResult.Ok($"{page}. sayfada {found.Count} soru bulundu.{(kept.Count > 0 ? $" Elle eklenen {kept.Count} soru korundu." : "")}");
    }

    /// <summary>Dokunulan yerdeki şık harfinin kutusu; orada yazı yoksa kutu null.</summary>
    /// <param name="first">Yeni sorunun ilk şıkkı: üstünde basılı numara da okunur.</param>
    public SnappedOption Snap(Exam exam, int page, double x, double y, bool first)
    {
        if (FreeformService.MapOf(exam) is not { FromCamera: true } map || page < 1 || page > map.PageCount) return new(null, null);
        var paper = store.Load(exam.Id, map.CameraPages[page - 1].File);
        if (paper.Snap(x, y) is not { } box) return new(null, null);

        // Numara, aynı sütunda üstteki sorunun bittiği yerden aşağıda ve başka soruda okunmamış olmalı.
        int? number = null;
        if (first)
        {
            var above = map.Questions.SelectMany(q => q.Options).Where(o => o.Page == page && o.Y + o.H < box.Y - 1 && Math.Abs(o.X - box.X) < 30).Select(o => o.Y + o.H).DefaultIfEmpty(0).Max();
            number = paper.NumbersAbove(box, above).Cast<int?>().FirstOrDefault(n => map.Questions.All(q => q.Printed != n));
        }
        return new(new MapArea { Page = page, X = box.X, Y = box.Y, W = box.Width, H = box.Height }, number);
    }

    // ------------------------------------------------------------------ Sorular ve cevap anahtarı

    public async Task<OperationResult> SaveAsync(Exam exam, PaperEdit edit)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.TanimiDuzenle);
        if (FreeformService.MapOf(exam) is not { FromCamera: true } map) return OperationResult.Fail("Önce soru kâğıdının sayfalarını ekleyin.");
        var edited = edit.Questions ?? [];
        if (edited.Count > AnswerSheetParser.MaxQuestions) return OperationResult.Fail($"En fazla {AnswerSheetParser.MaxQuestions} soru desteklenir.");

        bool OnPage(MapArea a) => a.Page >= 1 && a.Page <= map.PageCount && map.CameraPages[a.Page - 1] is var p
            && a is { X: >= 0, Y: >= 0, W: > 0, H: > 0 } && a.X + a.W <= p.Width + 0.5 && a.Y + a.H <= p.Height + 0.5;

        var questions = new List<FreeformQuestion>();
        foreach (var q in edited)
        {
            var options = q.Options ?? [];
            if (options.Count < 2 || options.Count > exam.OptionCount || !options.All(OnPage))
                return OperationResult.Fail($"{questions.Count + 1}. sorunun şıkları geçersiz. Sayfayı yenileyip yeniden deneyin.");
            var letters = "ABCDE"[..options.Count];
            questions.Add(new FreeformQuestion
            {
                Number = questions.Count + 1,
                Printed = q.Printed is > 0 and < 1000 ? q.Printed : null,
                Answer = q.Answer is { Length: 1 } a && letters.Contains(a[0]) ? a[0] : null,
                Options = [.. options.Select((o, i) => new FreeformOption { Letter = letters[i], Page = o.Page, X = o.X, Y = o.Y, W = o.W, H = o.H })]
            });
        }
        map.Questions = questions;
        map.NameArea = edit.NameArea is { } name && OnPage(name) ? name : null;
        map.NumberArea = edit.NumberArea is { } number && OnPage(number) ? number : null;
        await SaveAsync(exam, map);
        return OperationResult.Ok("Kaydedildi.");
    }

    /// <summary>
    /// Kayıt bitti: işaretlenen doğru şıklar cevap anahtarı olarak kaydedilip onaylanır, öğrenci kâğıtları okutulabilir.
    /// Sınavın durumu her adımda aynı iş akışı kurallarından geçer.
    /// </summary>
    public async Task<OperationResult> StartAsync(Exam exam, string? userId)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.TanimiDuzenle);
        if (FreeformService.MapOf(exam) is not { FromCamera: true, IsValid: true } map) return OperationResult.Fail("Önce soru kâğıdını kaydedin.");
        var open = map.Questions.Where(q => q.Answer is null).Select(q => q.Number).ToList();
        if (open.Count > 0)
            return OperationResult.Fail($"{open.Count} sorunun doğru cevabı seçilmedi: {string.Join(", ", open.Take(10))}{(open.Count > 10 ? "…" : "")}.");

        if (exam.Status == ExamStatus.Taslak && await processing.CompleteDefinitionAsync(exam) is { Succeeded: false } incomplete) return incomplete;
        var answers = string.Concat(map.Questions.Select(q => q.Answer));
        if ((await processing.LatestKeyAsync(exam.Id))?.Answers != answers
            && await processing.ScanAnswerKeyAsync(exam, answers, ScanSource.ManuelGiris, null, userId) is { Succeeded: false } refused) return refused;

        var result = await processing.ApproveAnswerKeyAsync(exam, userId);
        return result.Succeeded
            ? OperationResult.Ok($"Soru kâğıdı ve cevap anahtarı hazır: {map.PageCount} sayfa, {map.QuestionCount} soru. Öğrenci kâğıtlarını okutabilirsiniz.")
            : result;
    }

    /// <summary>Sınavın seçenek sayısı azaltıldıysa kayıtlı sorulardaki fazla şıklar çıkarılır.</summary>
    public static void TrimOptions(Exam exam)
    {
        if (FreeformService.MapOf(exam) is not { FromCamera: true } map) return;
        foreach (var q in map.Questions)
        {
            q.Options.RemoveAll(o => o.Letter >= 'A' + exam.OptionCount);
            if (q.Answer >= 'A' + exam.OptionCount) q.Answer = null;
        }
        exam.FreeformMapJson = map.ToJson();
    }

    // ------------------------------------------------------------------ Okuma

    /// <summary>Fotoğrafın kaçıncı sayfa olduğu (1'den); kayıtlı kâğıtla eşleşmiyorsa 0.</summary>
    /// <param name="likely">Beklenen sayfa (0'dan); önce o denenir.</param>
    public int IdentifyPage(Exam exam, FreeformMap map, byte[] image, int likely) =>
        PhotoPaperReader.Match(ImageTools.ToJpeg(image, 2400), PagesOf(exam, map), likely) is { } match ? match.Page + 1 : 0;

    public async Task<FreeformReadOutcome> ReadAsync(Exam exam, FreeformMap map, IReadOnlyList<byte[]> files)
    {
        if (files.Count > map.PageCount)
            throw new OmrException($"Bu sınavın kâğıdı {map.PageCount} sayfa, {files.Count} fotoğraf seçildi. Her seferinde bir öğrencinin kâğıdını okutun.");

        var registered = PagesOf(exam, map);
        var pages = new List<(byte[] Jpeg, MatchedPage Match)>();
        foreach (var file in files)
        {
            var jpeg = ImageTools.ToJpeg(file, 2400);
            var match = PhotoPaperReader.Match(jpeg, registered, pages.Count)
                ?? throw new OmrException((files.Count > 1 ? $"{pages.Count + 1}. fotoğraf" : "Fotoğraf")
                    + " kayıtlı soru kâğıdıyla eşleşmedi. Doğru sınavı seçtiğinizden emin olun; kâğıdın tamamı görünecek şekilde düz ve net çekin.");
            if (pages.Any(p => p.Match.Page == match.Page)) throw new OmrException($"{match.Page + 1}. sayfa birden fazla kez seçildi.");
            pages.Add((jpeg, match));
        }
        var missing = Enumerable.Range(1, map.PageCount).Except(pages.Select(p => p.Match.Page + 1)).ToList();
        if (missing.Count > 0)
            throw new OmrException($"Eksik sayfa: {string.Join(", ", missing)}. Kâğıdın tüm sayfalarını ({map.PageCount}) birlikte okutun.");

        pages.Sort((a, b) => a.Match.Page.CompareTo(b.Match.Page));
        var result = PhotoPaperReader.ReadAnswers(registered, [.. pages.Select(p => p.Match)], map.ToOptionBoxes(), map.QuestionCount);

        // Ad alanı gösterilmediyse ilk sayfanın üst kısmı görünür: ad ve numara çoğunlukla oradadır.
        var first = map.CameraPages[0];
        var name = Crop(map.NameArea) ?? pages[0].Match.Crop(new RectMm(0, 0, first.Width, Math.Min(45, first.Height / 5)));
        var number = Crop(map.NumberArea);

        var ids = new List<string>();
        foreach (var (jpeg, match) in pages)
            ids.Add(await images.SaveRawAsync(exam.Id, jpeg, match.Page == 0 ? name : null, match.Page == 0 ? number : null));
        return new FreeformReadOutcome(result.Answers, result.Confidence, result.Warnings, null, null, null, false, ids, name, number);

        byte[]? Crop(MapArea? area) => area is null ? null
            : pages[area.Page - 1].Match.Crop(new RectMm(area.X - 1.5, area.Y - 1.5, area.W + 3, area.H + 3)); // yazı çizgiyi biraz taşabilir
    }

    // ------------------------------------------------------------------ Yardımcılar

    private static readonly OperationResult NoPage = OperationResult.Fail("Sayfa bulunamadı. Sayfayı yenileyip yeniden deneyin.");

    private List<PhotoPage> PagesOf(Exam exam, FreeformMap map) => [.. map.CameraPages.Select(p => store.Load(exam.Id, p.File))];

    private static FreeformMap? Editable(Exam exam, int page)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.TanimiDuzenle);
        return FreeformService.MapOf(exam) is { FromCamera: true } map && page >= 1 && page <= map.PageCount ? map : null;
    }

    /// <summary>Sayfanın sorularını, sonraki sayfaların sorularından önceye ekler; ardından basılı numaralarına göre sıralar.</summary>
    private static void AddQuestions(FreeformMap map, int page, IReadOnlyList<FoundQuestion> found)
    {
        var at = map.Questions.FindIndex(q => q.Options[0].Page > page);
        map.Questions.InsertRange(at < 0 ? map.Questions.Count : at, found.Select(q => new FreeformQuestion
        {
            Printed = q.Number,
            Options = [.. q.Options.Select(o => new FreeformOption { Letter = o.Letter, Page = page, X = o.Box.X, Y = o.Box.Y, W = o.Box.Width, H = o.Box.Height })]
        }));
        map.SortByPrintedNumber();
    }

    private static void Renumber(FreeformMap map, Func<int, int> page, int removed = 0)
    {
        foreach (var o in map.Questions.SelectMany(q => q.Options)) o.Page = page(o.Page);
        map.NameArea = Move(map.NameArea);
        map.NumberArea = Move(map.NumberArea);

        MapArea? Move(MapArea? area)
        {
            if (area is null || area.Page == removed) return null;
            area.Page = page(area.Page);
            return area;
        }
    }

    private async Task SaveAsync(Exam exam, FreeformMap map)
    {
        for (var i = 0; i < map.Questions.Count; i++) map.Questions[i].Number = i + 1;
        map.PageCount = map.CameraPages.Count;
        map.BaselinePages = [.. Enumerable.Range(1, map.PageCount)]; // boş kâğıt zaten bu fotoğraflar
        exam.FreeformMapJson = map.PageCount == 0 ? null : map.ToJson();
        exam.QuestionCount = map.QuestionCount == 0 ? null : map.QuestionCount;
        await db.SaveChangesAsync();
    }
}

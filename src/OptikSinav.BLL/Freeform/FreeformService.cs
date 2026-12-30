using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Workflow;
using OptikSinav.Omr;
using OptikSinav.DAL;

namespace OptikSinav.BLL.Freeform;

/// <summary>Serbest kâğıt okumasının sonucu (kayıt yapılmaz; kullanıcı kontrol edip kaydeder).</summary>
/// <param name="CopyNo">QR koddaki kopya numarası; kamerayla kaydedilmiş (karekodsuz) kâğıtta null.</param>
public sealed record FreeformReadOutcome(
    string Answers,
    double Confidence,
    IReadOnlyList<string> Warnings,
    int? CopyNo,
    string? StudentNumber,
    string? StudentName,
    bool FromRoster,
    IReadOnlyList<string> ImageIds,
    byte[] NameImagePng,
    byte[]? NumberImagePng);

/// <summary>
/// Serbest sınav kâğıdının PDF ile kullanımı (senaryo 2). Kâğıt kamerayla kaydedildiyse iş <see cref="QuestionPaperService"/>'e geçer.
///  1. Öğretmen sınav PDF'ini yükler → soru haritası çıkarılır.
///  2. Okumaya hazır PDF indirilir: kenar boşluklarına köşe işaretleri, QR (sınav/kopya/sayfa) ve kimlik satırı basılır.
///  3. Öğretmen kopyasının BOŞ sayfaları okutulur → her sayfa için referans (ilk okutulan kâğıt).
///  4. Cevap anahtarı ve öğrenci kâğıtları, tüm sayfalarıyla birlikte okutulur.
/// </summary>
public partial class FreeformService(
    ApplicationDbContext db,
    AuditService audit,
    ScanImageStore images,
    QuestionPaperStore store,
    QuestionPaperService camera)
{
    public const long MaxPdfBytes = 20 * 1024 * 1024;
    public const int MaxCopies = 500;

    private string SourcePdfPath(int examId) => store.PathOf(examId, "source.pdf");
    private string BaselinePath(int examId, int page) => store.PathOf(examId, $"blank-p{page}.png");

    public static FreeformMap? MapOf(Exam exam) => FreeformMap.FromJson(exam.FreeformMapJson);

    // ------------------------------------------------------------------ 1. PDF yükleme

    public async Task<OperationResult> UploadPdfAsync(Exam exam, UploadedFile? file)
    {
        if (exam.SheetType != SheetType.SerbestKagit)
            return OperationResult.Fail("Bu sınav optik form kullanıyor. PDF yüklemek için sınav bilgilerinde kâğıt türünü 'Serbest sınav kâğıdı' yapın.");
        ExamWorkflow.Apply(exam.Status, ExamAction.TanimiDuzenle);
        if (await db.AnswerKeys.AnyAsync(k => k.ExamId == exam.Id))
            return OperationResult.Fail("Cevap anahtarı okutulduktan sonra sınav PDF'i değiştirilemez.");
        if (file is null || file.Length == 0) return OperationResult.Fail("PDF dosyası seçilmedi.");
        if (file.Length > MaxPdfBytes) return OperationResult.Fail("PDF en fazla 20 MB olabilir.");

        var pdf = await file.ReadAsync();
        if (pdf.Length < 5 || pdf[0] != '%' || pdf[1] != 'P' || pdf[2] != 'D' || pdf[3] != 'F')
            return OperationResult.Fail("Dosya bir PDF değil. Sınavı Word'de 'Farklı Kaydet → PDF' ile kaydedin.");

        var map = QuestionMapExtractor.Extract(pdf, exam.OptionCount);

        var dir = store.Dir(exam.Id);
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir, "blank-p*.png")) File.Delete(old); // yeni PDF → eski referanslar geçersiz
        foreach (var old in MapOf(exam)?.CameraPages ?? []) store.Delete(exam.Id, old.File);
        await File.WriteAllBytesAsync(SourcePdfPath(exam.Id), pdf);

        exam.FreeformMapJson = map.ToJson();
        exam.QuestionCount = map.IsValid ? map.QuestionCount : null;
        audit.Add("SinavPdfYuklendi", nameof(Exam), exam.Id,
            $"{file.Name}: {map.PageCount} sayfa, {map.QuestionCount} soru, {map.Errors.Count} hata");
        await db.SaveChangesAsync();

        return map.IsValid
            ? (map.Warnings.Count == 0
                ? OperationResult.Ok($"PDF okundu: {map.PageCount} sayfa, {map.QuestionCount} soru. Soru haritasını kontrol edip okumaya hazır PDF'i indirin.")
                : OperationResult.Warn($"PDF okundu ({map.QuestionCount} soru) ancak uyarılar var; soru haritasını kontrol edin."))
            : OperationResult.Warn("PDF yüklendi ancak okumaya hazır değil: " + string.Join(" ", map.Errors.Take(3)));
    }

    // ------------------------------------------------------------------ 2. Okumaya hazır PDF

    public async Task<(byte[] Pdf, string FileName)> BuildStampedPdfAsync(Exam exam, int copies, string? roster)
    {
        var map = MapOf(exam);
        if (map is not { IsValid: true, FromCamera: false }) throw new InvalidOperationException("Geçerli bir soru haritası yok; önce sınav PDF'ini yükleyin.");
        var source = SourcePdfPath(exam.Id);
        if (!File.Exists(source)) throw new InvalidOperationException("Sınav PDF'i bulunamadı; yeniden yükleyin.");

        var entries = ParseRoster(roster);
        var list = new List<StampCopy>
        {
            // Öğretmen kopyası iki kez: biri boş kâğıt referansı, biri cevap anahtarı için.
            new(PdfStamper.TeacherCopy, null),
            new(PdfStamper.TeacherCopy, null)
        };

        if (entries.Count > 0)
        {
            list.AddRange(entries.Select(e => new StampCopy(e.CopyNo, new FrameIdentity(e.StudentNumber, e.StudentName))));
        }
        else
        {
            copies = Math.Clamp(copies, 1, MaxCopies);
            list.AddRange(Enumerable.Range(1, copies).Select(i => new StampCopy(i, null)));
        }

        // Kopya numarası → öğrenci eşlemesi okumada kimliği belirler; listesiz basımda eşleme yoktur.
        map.Roster = entries;
        exam.FreeformMapJson = map.ToJson();
        audit.Add("OkumayaHazirPdfUretildi", nameof(Exam), exam.Id,
            entries.Count > 0 ? $"{entries.Count} öğrenciye özel kopya" : $"{list.Count - 2} isimsiz kopya");
        await db.SaveChangesAsync();

        var pdf = PdfStamper.Stamp(await File.ReadAllBytesAsync(source), exam.Id, list);
        return (pdf, $"Sinav_{exam.Id}_okumaya_hazir.pdf");
    }

    [GeneratedRegex(@"^\s*(\d{1,20})\s*[;,\t]\s*(.+?)\s*$")]
    private static partial Regex RosterLineRegex();

    /// <summary>Öğrenci listesi: her satırda "numara;ad soyad" (noktalı virgül, virgül veya sekme). Excel'den yapıştırılabilir.</summary>
    public static List<RosterEntry> ParseRoster(string? roster)
    {
        var result = new List<RosterEntry>();
        if (string.IsNullOrWhiteSpace(roster)) return result;
        foreach (var line in roster.Split('\n'))
        {
            var m = RosterLineRegex().Match(line);
            if (!m.Success) continue;
            result.Add(new RosterEntry
            {
                CopyNo = result.Count + 1,
                StudentNumber = m.Groups[1].Value,
                StudentName = m.Groups[2].Value.Length > 100 ? m.Groups[2].Value[..100] : m.Groups[2].Value
            });
            if (result.Count >= MaxCopies) break;
        }
        return result;
    }

    // ------------------------------------------------------------------ 3. Boş kâğıt referansı

    public async Task<OperationResult> ScanBlankAsync(Exam exam, IReadOnlyList<UploadedFile> files)
    {
        ExamWorkflow.Apply(exam.Status, ExamAction.TanimiDuzenle);
        var map = MapOf(exam);
        if (map is not { IsValid: true }) return OperationResult.Fail("Önce sınav PDF'ini yükleyin.");
        if (map.FromCamera) return OperationResult.Fail("Bu sınavın boş kâğıdı kamerayla zaten kaydedildi; yeniden okutmaya gerek yok.");
        if (files.Count == 0) return OperationResult.Fail("Görüntü seçilmedi.");

        var done = new List<int>();
        foreach (var file in files)
        {
            var scan = FreeformReader.ScanPage(await ReadJpegAsync(file));
            CheckExam(scan.Qr, exam);
            if (scan.Qr.Page < 1 || scan.Qr.Page > map.PageCount)
                throw new OmrException($"QR koddaki sayfa numarası ({scan.Qr.Page}) sınavın sayfa sayısıyla uyuşmuyor.");

            Directory.CreateDirectory(store.Dir(exam.Id));
            await File.WriteAllBytesAsync(BaselinePath(exam.Id, scan.Qr.Page), FreeformReader.BuildBaseline(scan));
            if (!map.BaselinePages.Contains(scan.Qr.Page)) map.BaselinePages.Add(scan.Qr.Page);
            done.Add(scan.Qr.Page);
        }

        map.BaselinePages.Sort();
        exam.FreeformMapJson = map.ToJson();
        audit.Add("BosKagitOkutuldu", nameof(Exam), exam.Id, "Sayfa " + string.Join(", ", done));
        await db.SaveChangesAsync();

        var missing = Enumerable.Range(1, map.PageCount).Except(map.BaselinePages).ToList();
        return missing.Count == 0
            ? OperationResult.Ok($"Boş kâğıt referansı tamamlandı ({map.PageCount} sayfa). Şimdi cevap anahtarını okutabilirsiniz.")
            : OperationResult.Warn($"Sayfa {string.Join(", ", done)} kaydedildi. Eksik sayfa: {string.Join(", ", missing)}.");
    }

    // ------------------------------------------------------------------ 4. Okuma (anahtar / öğrenci)

    /// <summary>Sayfanın hangi kâğıda (kopya) ve kaçıncı sayfaya ait olduğu; toplu okutmada sayfaları gruplamak için.</summary>
    public static (int CopyNo, int Page) IdentifyPage(Exam exam, byte[] image)
    {
        var qr = FreeformReader.ScanPage(ImageTools.ToJpeg(image, 2400)).Qr;
        CheckExam(qr, exam);
        return (qr.CopyNo, qr.Page);
    }

    public async Task<FreeformReadOutcome> ReadAsync(Exam exam, IReadOnlyList<byte[]> files, bool isAnswerKey)
    {
        var map = MapOf(exam);
        if (map is not { IsValid: true }) throw new OmrException("Bu sınavın soru haritası hazır değil.");
        if (!map.BaselineComplete)
            throw new OmrException("Önce öğretmen kopyasının boş sayfalarını okutun (boş kâğıt referansı eksik).");
        if (files.Count == 0) throw new OmrException("Görüntü seçilmedi.");
        if (map.FromCamera) return await camera.ReadAsync(exam, map, files);

        var pages = new List<(byte[] Jpeg, FreeformPageScan Scan)>();
        foreach (var file in files)
        {
            var jpeg = ImageTools.ToJpeg(file, 2400);
            var scan = FreeformReader.ScanPage(jpeg);
            CheckExam(scan.Qr, exam);
            pages.Add((jpeg, scan));
        }

        var copies = pages.Select(p => p.Scan.Qr.CopyNo).Distinct().ToList();
        if (copies.Count > 1)
            throw new OmrException($"Seçilen sayfalar farklı kâğıtlara ait (kopya {string.Join(", ", copies)}). Bir öğrencinin sayfalarını birlikte okutun.");
        var copyNo = copies[0];
        if (!isAnswerKey && copyNo == PdfStamper.TeacherCopy)
            throw new OmrException("Bu bir öğretmen kopyası; öğrenci kâğıdı olarak okutulamaz.");

        var duplicate = pages.GroupBy(p => p.Scan.Qr.Page).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new OmrException($"Sayfa {duplicate.Key} birden fazla kez seçildi.");
        var missing = Enumerable.Range(1, map.PageCount).Except(pages.Select(p => p.Scan.Qr.Page)).ToList();
        if (missing.Count > 0)
            throw new OmrException($"Eksik sayfa: {string.Join(", ", missing)}. Kâğıdın tüm sayfalarını ({map.PageCount}) birlikte okutun.");

        var withBaseline = new List<(FreeformPageScan, bool[])>();
        foreach (var (_, scan) in pages)
            withBaseline.Add((scan, FreeformReader.DecodeBaseline(await File.ReadAllBytesAsync(BaselinePath(exam.Id, scan.Qr.Page)))));

        var result = FreeformReader.ReadAnswers(withBaseline, map.ToOptionBoxes(), map.QuestionCount);

        var ordered = pages.OrderBy(p => p.Scan.Qr.Page).ToList();
        var first = ordered[0].Scan;
        var ids = new List<string>();
        foreach (var (jpeg, scan) in ordered)
            ids.Add(await images.SaveRawAsync(exam.Id, jpeg,
                scan.Qr.Page == 1 ? scan.NameImagePng : null, scan.Qr.Page == 1 ? scan.NumberImagePng : null));

        var student = isAnswerKey ? null : map.StudentForCopy(copyNo);
        var warnings = result.Warnings.ToList();
        if (!isAnswerKey && student is null)
            warnings.Add("Kâğıt öğrenci listesiyle basılmamış: ad-soyad ve numarayı kimlik satırından okuyup girin.");

        return new FreeformReadOutcome(result.Answers, result.Confidence, warnings, copyNo,
            student?.StudentNumber, student?.StudentName, student is not null, ids, first.NameImagePng, first.NumberImagePng);
    }

    private static async Task<byte[]> ReadJpegAsync(UploadedFile file)
    {
        if (file.Length > ScanImageStore.MaxUploadBytes) throw new OmrException("Görüntü en fazla 15 MB olabilir.");
        return ImageTools.ToJpeg(await file.ReadAsync(), 2400); // EXIF silinir, boyut küçülür
    }

    private static void CheckExam(SheetQr qr, Exam exam)
    {
        if (qr.ExamId != exam.Id)
            throw new OmrException($"Bu kâğıt başka bir sınava ait (QR: sınav #{qr.ExamId}). Doğru sınavı seçtiğinizden emin olun.");
    }
}

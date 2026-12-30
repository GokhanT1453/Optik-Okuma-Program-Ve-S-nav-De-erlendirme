using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.Omr.Templates;
using OptikSinav.DAL;

namespace OptikSinav.BLL.Templates;

/// <summary>Şablona göre okunmuş bir kâğıt (kayıt yapılmaz; kullanıcı kontrol edip kaydeder).</summary>
public sealed record TemplateExamRead(TemplateReadResult Result, string ImageId);

/// <summary>Şablon listesindeki bir satır.</summary>
public class TemplateListItem
{
    public FormTemplate Template { get; set; } = null!;

    /// <summary>Kullanıcının bu şablonla hazırladığı sınavlar.</summary>
    public int ExamCount { get; set; }

    /// <summary>Kullanıcının kendi şablonu; değilse kurumun ortak şablonudur ve değiştirilemez.</summary>
    public bool IsOwn { get; set; }
}

/// <summary>Düzenleyicide açılan şablon.</summary>
/// <param name="Locked">Okutulmuş bir sınavda kullanılıyor: alanları değiştirilemez.</param>
public sealed record TemplateDetails(FormTemplate Entity, OmrTemplate Definition, bool Locked, bool IsOwn, int ExamCount);

/// <summary>Sınav formundaki şablon seçeneği.</summary>
public sealed record TemplateOption(int Id, string Text);

/// <summary>
/// Kayıtlı optik şablonları:
///  1. Boş formun fotoğrafı / taraması yüklenir → kâğıt bulunur, düzleştirilir, şablon görüntüsü saklanır.
///  2. Kullanıcı düzenleyicide alanları çizer → yuvarlaklar basılı yerlerine oturtulur, baskı rengi belirlenir.
///  3. Doldurulmuş örnekle test edilir.
///  4. Sınavda şablon seçilir; anahtar ve öğrenci kâğıtları bu şablona göre okunur.
/// Okutulmuş sınavda kullanılan şablon değiştirilemez (sonuçlar tutarlı kalsın); gerekirse kopyası düzenlenir.
/// </summary>
public class TemplateService(ApplicationDbContext db, CourseAccessService access, AuditService audit, ScanImageStore images, StorageFolders folders)
{
    public const int MaxRegions = 40;

    private string Root => folders.FormTemplates;

    public string ImageFullPath(FormTemplate t) => Path.Combine(Root, Path.GetFileName(t.ImagePath));

    public static OmrTemplate Definition(FormTemplate t) => OmrTemplate.FromJson(t.TemplateJson);

    /// <summary>Şablon okutulmuş (anahtarı olan) bir sınavda kullanılıyor mu? Kullanılıyorsa alanları değiştirilemez.</summary>
    public Task<bool> IsLockedAsync(int templateId) =>
        db.Exams.AnyAsync(e => e.FormTemplateId == templateId && e.AnswerKeys.Any());

    // ------------------------------------------------------------------ Bulma

    private static string? IdOf(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier);

    public Task<List<TemplateListItem>> ListAsync(ClaimsPrincipal user)
    {
        var userId = IdOf(user);
        return access.Templates(user).AsNoTracking().OrderByDescending(t => t.IsActive).ThenBy(t => t.Name)
            .Select(t => new TemplateListItem { Template = t, IsOwn = t.CreatedById == userId, ExamCount = t.Exams.Count(e => e.CreatedById == userId) })
            .ToListAsync();
    }

    /// <summary>Kullanıcının seçebildiği şablon; yalnızca göstermek ve denemek için.</summary>
    public Task<FormTemplate?> FindAsync(ClaimsPrincipal user, int id) => access.Templates(user).AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);

    /// <summary>Kullanıcının değiştirebildiği, kendi şablonu.</summary>
    public Task<FormTemplate?> FindOwnAsync(ClaimsPrincipal user, int id) => access.OwnTemplates(user).FirstOrDefaultAsync(t => t.Id == id);

    public async Task<TemplateDetails?> DetailsAsync(ClaimsPrincipal user, int id)
    {
        if (await FindAsync(user, id) is not { } entity) return null;
        var userId = IdOf(user);
        var isOwn = entity.CreatedById == userId;
        return new TemplateDetails(entity, Definition(entity), await IsLockedAsync(id), isOwn,
            await db.Exams.CountAsync(e => e.FormTemplateId == id && (e.CreatedById == userId || isOwn))); // ortak şablonda başkalarının sınavları sayılmaz
    }

    /// <summary>Sınav formunda seçilebilen şablonlar.</summary>
    /// <param name="selected">Sınavın kayıtlı şablonu; pasife alınmış olsa da listede kalır.</param>
    public Task<List<TemplateOption>> OptionsAsync(ClaimsPrincipal user, int? selected) => access.Templates(user)
        .Where(t => (t.IsActive && t.QuestionCount > 0) || t.Id == selected).OrderBy(t => t.Name)
        .Select(t => new TemplateOption(t.Id, t.Name + " (" + t.QuestionCount + " soru, " + t.OptionCount + " şık)")).ToListAsync();

    // ------------------------------------------------------------------ 1. Oluşturma

    public async Task<FormTemplate> CreateAsync(string name, string? description, UploadedFile photo, string? userId)
    {
        var jpeg = await ReadImageAsync(photo);
        var blank = TemplateBuilder.CreateFromBlank(jpeg);

        var fileName = Guid.NewGuid().ToString("N") + ".jpg";
        Directory.CreateDirectory(Root);
        await File.WriteAllBytesAsync(Path.Combine(Root, fileName), blank.CanonicalJpeg);

        var entity = new FormTemplate
        {
            Name = name.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            TemplateJson = blank.Template.ToJson(),
            ImagePath = fileName,
            CreatedById = userId,
            InstitutionId = await InstitutionOfAsync(userId)
        };
        db.FormTemplates.Add(entity);
        await db.SaveChangesAsync();
        audit.Add("SablonOlusturuldu", nameof(FormTemplate), entity.Id,
            $"{entity.Name} ({(blank.Template.Anchor == AnchorMode.CornerMarks ? "köşe işaretleri" : "kâğıt kenarı")})");
        await db.SaveChangesAsync();
        return entity;
    }

    private Task<int?> InstitutionOfAsync(string? userId) => db.Users.Where(u => u.Id == userId).Select(u => u.InstitutionId).FirstOrDefaultAsync();

    /// <summary>Aynı görüntü ve alanlarla yeni şablon (kilitli veya başkasının tanıttığı şablonu değiştirmek için).</summary>
    public async Task<FormTemplate> DuplicateAsync(FormTemplate source, string? userId)
    {
        var fileName = Guid.NewGuid().ToString("N") + ".jpg";
        File.Copy(ImageFullPath(source), Path.Combine(Root, fileName));
        var copy = new FormTemplate
        {
            Name = (source.Name + " (kopya)") is { Length: <= 120 } n ? n : source.Name,
            Description = source.Description,
            TemplateJson = source.TemplateJson,
            ImagePath = fileName,
            QuestionCount = source.QuestionCount,
            OptionCount = source.OptionCount,
            CreatedById = userId,
            InstitutionId = await InstitutionOfAsync(userId)
        };
        db.FormTemplates.Add(copy);
        await db.SaveChangesAsync();
        audit.Add("SablonKopyalandi", nameof(FormTemplate), copy.Id, $"Kaynak #{source.Id}");
        await db.SaveChangesAsync();
        return copy;
    }

    // ------------------------------------------------------------------ 2. Alanlar

    public async Task<OperationResult> SaveRegionsAsync(FormTemplate entity, IReadOnlyList<TemplateRegion> regions)
    {
        if (await IsLockedAsync(entity.Id))
            return OperationResult.Fail("Bu şablon cevap anahtarı okutulmuş bir sınavda kullanılıyor; değiştirilemez. Şablonun kopyasını oluşturup onu düzenleyin.");
        if (regions.Count > MaxRegions) return OperationResult.Fail($"En fazla {MaxRegions} alan tanımlanabilir.");
        if (regions.Count(r => r.Type == RegionType.StudentNumber) > 1) return OperationResult.Fail("Yalnızca bir öğrenci numarası alanı tanımlanabilir.");
        if (regions.Count(r => r.Type == RegionType.Name) > 1) return OperationResult.Fail("Yalnızca bir ad-soyad alanı tanımlanabilir.");
        if (regions.Count(r => r.Type == RegionType.Booklet) > 1) return OperationResult.Fail("Yalnızca bir kitapçık türü alanı tanımlanabilir.");

        var template = Definition(entity);
        template.Regions = regions.Select(r => new TemplateRegion
        {
            Id = string.IsNullOrWhiteSpace(r.Id) || r.Id.Length > 20 ? Guid.NewGuid().ToString("N")[..8] : r.Id,
            Type = r.Type,
            Label = r.Label is { Length: > 40 } l ? l[..40] : r.Label,
            X = r.X, Y = r.Y, W = r.W, H = r.H,
            Rows = r.Rows, Columns = r.Columns,
            ChoicesAcross = r.ChoicesAcross,
            FirstQuestion = r.FirstQuestion
        }).ToList();

        // Soru numaraları çakışmamalı (iki blok aynı soruyu içermesin).
        var answerRegions = template.Regions.Where(r => r.Type == RegionType.Answers).ToList();
        foreach (var r in answerRegions)
            if (r.Rows < 1 || r.Columns < 1) return OperationResult.Fail("Cevap alanında satır ve sütun sayısı en az 1 olmalı.");
        var ranges = answerRegions.Select(r => (From: Math.Max(1, r.FirstQuestion), To: Math.Max(1, r.FirstQuestion) + (r.ChoicesAcross ? r.Rows : r.Columns) - 1))
            .OrderBy(x => x.From).ToList();
        for (var i = 1; i < ranges.Count; i++)
            if (ranges[i].From <= ranges[i - 1].To)
                return OperationResult.Fail($"Cevap alanlarının soru numaraları çakışıyor ({ranges[i - 1].From}-{ranges[i - 1].To} ve {ranges[i].From}-{ranges[i].To}).");
        // Cevap anahtarı ve kâğıtlar AnswerSheetParser'dan geçtiği için sınır onunla aynı olmalı.
        if (ranges.Count > 0 && ranges[^1].To > BLL.Scoring.AnswerSheetParser.MaxQuestions)
            return OperationResult.Fail($"En fazla {BLL.Scoring.AnswerSheetParser.MaxQuestions} soru tanımlanabilir.");

        try
        {
            TemplateBuilder.Prepare(template, await File.ReadAllBytesAsync(ImageFullPath(entity)));
        }
        catch (OmrException ex)
        {
            return OperationResult.Fail(ex.Message);
        }

        entity.TemplateJson = template.ToJson();
        entity.QuestionCount = template.QuestionCount;
        entity.OptionCount = template.OptionCount;
        entity.UpdatedAt = DateTime.UtcNow;
        audit.Add("SablonAlanlariKaydedildi", nameof(FormTemplate), entity.Id,
            $"{template.Regions.Count} alan, {template.QuestionCount} soru, {template.OptionCount} şık, mürekkep kanalı {template.Ink}");
        await db.SaveChangesAsync();

        var gaps = Enumerable.Range(1, template.QuestionCount).Except(template.Regions
            .Where(r => r.Type == RegionType.Answers).SelectMany(r => r.Bubbles.Select(b => b.Item))).ToList();
        if (template.QuestionCount == 0)
            return OperationResult.Warn("Alanlar kaydedildi ancak cevap alanı yok; şablon okumaya hazır değil.");
        // Izgara basılı yuvarlaklara oturmadıysa okuma güvenilmez: kullanıcı test etmeden önce bilsin.
        var loose = template.Regions.Where(r => r.Type != RegionType.Name && r.FitQuality < 0.8)
            .Select(r => r.Type switch
            {
                RegionType.StudentNumber => "öğrenci numarası",
                RegionType.Booklet => "kitapçık türü",
                _ => $"{r.FirstQuestion}-{r.FirstQuestion + r.ItemCount - 1}. sorular"
            }).ToList();
        if (loose.Count > 0)
            return OperationResult.Warn($"Kaydedildi, ancak şu alanlarda yuvarlaklar basılı yerlerine oturmadı: {string.Join(", ", loose)}. " +
                "Her sütun bloğunu ayrı bir alan olarak çizin; satır ve şık sayısının formdakiyle aynı olduğunu denetleyin.");
        if (gaps.Count > 0)
            return OperationResult.Warn($"Kaydedildi ({template.QuestionCount} soru). Hiçbir alanda olmayan soru numaraları: {string.Join(", ", gaps.Take(10))}{(gaps.Count > 10 ? "…" : "")}.");
        return OperationResult.Ok($"Şablon kaydedildi: {template.QuestionCount} soru, {template.OptionCount} şık" +
            (template.Ink != InkChannel.Luma ? $", renkli baskı ayıklanıyor ({InkName(template.Ink)})." : "."));
    }

    public async Task<OperationResult> RotateAsync(FormTemplate entity)
    {
        if (await IsLockedAsync(entity.Id))
            return OperationResult.Fail("Bu şablon okutulmuş bir sınavda kullanılıyor; değiştirilemez.");
        var path = ImageFullPath(entity);
        var rotated = TemplateBuilder.Rotate(Definition(entity), await File.ReadAllBytesAsync(path));
        await File.WriteAllBytesAsync(path, rotated.CanonicalJpeg);
        entity.TemplateJson = rotated.Template.ToJson();
        entity.QuestionCount = 0;
        entity.OptionCount = 0;
        entity.UpdatedAt = DateTime.UtcNow;
        audit.Add("SablonDonduruldu", nameof(FormTemplate), entity.Id);
        await db.SaveChangesAsync();
        return OperationResult.Ok("Şablon görüntüsü 90° döndürüldü. Alanları yeniden çizin.");
    }

    public async Task<OperationResult> ToggleActiveAsync(FormTemplate entity)
    {
        entity.IsActive = !entity.IsActive;
        entity.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return OperationResult.Ok(entity.IsActive ? "Şablon aktif; sınavlarda seçilebilir." : "Şablon pasife alındı; yeni sınavlarda görünmez.");
    }

    public async Task<OperationResult> DeleteAsync(FormTemplate entity)
    {
        if (await db.Exams.AnyAsync(e => e.FormTemplateId == entity.Id))
            return OperationResult.Fail("Bu şablonu kullanan sınavlar var; silinemez. Yeni sınavlarda görünmemesi için pasife alın.");
        var path = ImageFullPath(entity);
        db.FormTemplates.Remove(entity);
        audit.Add("SablonSilindi", nameof(FormTemplate), entity.Id, entity.Name);
        await db.SaveChangesAsync();
        if (File.Exists(path)) File.Delete(path);
        return OperationResult.Ok("Şablon silindi.");
    }

    // ------------------------------------------------------------------ 3-4. Okuma

    /// <summary>Şablon testi: doldurulmuş örnek okunur, hiçbir şey kaydedilmez.</summary>
    public async Task<TemplateReadResult> TestAsync(FormTemplate entity, UploadedFile photo)
    {
        var jpeg = await ReadImageAsync(photo);
        var (template, image) = await LoadForReadingAsync(entity);
        return TemplateReader.Read(template, jpeg, image);
    }

    /// <summary>
    /// Okumada kullanılacak tanım ve şablon görüntüsü. Yuvarlakları eski yöntemle oturtulmuş kayıt, düzenleyicide yeniden
    /// kaydedilmiş gibi güncellenir; okutulmuş sınavda kullanılan (kilitli) şablona dokunulmaz ki sonuçlar tutarlı kalsın.
    /// </summary>
    private async Task<(OmrTemplate Template, byte[] Image)> LoadForReadingAsync(FormTemplate entity)
    {
        var template = Definition(entity);
        var image = await File.ReadAllBytesAsync(ImageFullPath(entity));
        if (template.FitVersion >= TemplateBuilder.CurrentFit || !template.IsUsable || await IsLockedAsync(entity.Id)) return (template, image);

        TemplateBuilder.Prepare(template, image);
        var (old, json) = (entity.TemplateJson, template.ToJson());
        await db.FormTemplates.Where(t => t.Id == entity.Id && t.TemplateJson == old) // bu arada düzenlendiyse üzerine yazma
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.TemplateJson, json));
        audit.Add("SablonYenidenOturtuldu", nameof(FormTemplate), entity.Id, "Yuvarlaklar yeni yöntemle basılı yerlerine oturtuldu");
        await db.SaveChangesAsync();
        return (template, image);
    }

    /// <summary>Sınav için okuma: görüntü (ve kimlik kırpıntıları) sınavın tarama klasörüne kaydedilir.</summary>
    public async Task<TemplateExamRead> ReadForExamAsync(Exam exam, byte[] photo)
    {
        var entity = exam.FormTemplateId is null ? null : await db.FormTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == exam.FormTemplateId);
        if (entity is not { IsReady: true }) throw new OmrException("Sınavın optik şablonu bulunamadı veya okumaya hazır değil.");

        var jpeg = ImageTools.ToJpeg(photo, 2400);
        var (template, image) = await LoadForReadingAsync(entity);
        var result = TemplateReader.Read(template, jpeg, image);
        var imageId = await images.SaveRawAsync(exam.Id, jpeg, result.NameImagePng, result.NumberImagePng);
        return new TemplateExamRead(result, imageId);
    }

    private static async Task<byte[]> ReadImageAsync(UploadedFile? file)
    {
        if (file is null || file.Length == 0) throw new OmrException("Görüntü seçilmedi.");
        if (file.Length > ScanImageStore.MaxUploadBytes) throw new OmrException("Görüntü en fazla 15 MB olabilir.");
        return ImageTools.ToJpeg(await file.ReadAsync(), 2400); // EXIF silinir, boyut küçülür; görüntü olmayan dosya reddedilir
    }

    public static string InkName(InkChannel ink) => ink switch
    {
        InkChannel.Red => "pembe/kırmızı baskı",
        InkChannel.Green => "yeşil baskı",
        InkChannel.Blue => "mavi baskı",
        _ => "siyah baskı"
    };
}

using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>Sınav bilgileri ve iş akışı durumu (Exams).</summary>
public class Exam
{
    public int Id { get; set; }

    public int CourseId { get; set; }
    public Course Course { get; set; } = null!;

    /// <summary>Seçimlerden oluşturulan tam ad (<see cref="ExamNaming"/>); elle yazılmaz.</summary>
    [Required, MaxLength(ExamNaming.MaxLength)]
    public string Title { get; set; } = string.Empty;

    public ExamType ExamType { get; set; }

    /// <summary>Aynı türden kaçıncı sınav olduğu ("2. Vize Sınavı"); tek ise null.</summary>
    public int? Sequence { get; set; }

    /// <summary>Adın sonuna eklenen isteğe bağlı ayırt edici bilgi, ör. "1. Öğretim".</summary>
    [MaxLength(ExamNaming.MaxNoteLength)]
    public string? TitleNote { get; set; }

    public DateTime ExamDate { get; set; }

    /// <summary>Seçenek sayısı (4 → A-D, 5 → A-E).</summary>
    public int OptionCount { get; set; } = 5;

    /// <summary>
    /// Soru sayısı, sınav tanımında GİRİLMEZ: ilk okutulan kâğıt olan cevap anahtarından belirlenir
    /// (cevap anahtarı standart hazırlanmamış olabilir). Anahtar okunana kadar null'dur.
    /// </summary>
    public int? QuestionCount { get; set; }

    /// <summary>Sınavın toplam puanı; soru puanları anahtar okunduğunda eşit dağıtılır.</summary>
    public double TotalPoints { get; set; } = 100;

    public ScoringMethod ScoringMethod { get; set; }

    /// <summary>Kitapçık türü (soru grubu) sayısı: 1 = tek tip, 2 = A-B, 4 = A-D. Her türün ayrı cevap anahtarı olur.</summary>
    public int BookletCount { get; set; } = 1;

    /// <summary>B, C, D kitapçıklarındaki soruların A kitapçığındaki numaraları (<see cref="Entities.BookletOrder"/>); isteğe bağlı.</summary>
    [MaxLength(3000)]
    public string? BookletOrder { get; set; }

    public CancelRule CancelRule { get; set; }

    public SheetType SheetType { get; set; } = SheetType.OptikForm;

    /// <summary>
    /// Serbest sınav kâğıdında soru haritası (JSON): şıkların sayfa ve konumları, boş kâğıt referans durumu,
    /// öğrenci listesi. Öğretmenin PDF'inden çıkarılır. Optik formda null.
    /// </summary>
    public string? FreeformMapJson { get; set; }

    /// <summary>Kayıtlı optik şablonu (SheetType = KayitliSablon ise zorunlu).</summary>
    public int? FormTemplateId { get; set; }
    public FormTemplate? FormTemplate { get; set; }

    public ExamStatus Status { get; set; } = ExamStatus.Taslak;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [MaxLength(450)]
    public string? CreatedById { get; set; }

    public DateTime? FinalizedAt { get; set; }

    [MaxLength(450)]
    public string? FinalizedById { get; set; }

    /// <summary>Eşzamanlı güncellemelerde (iki cihazdan aynı anda işlem) veri kaybını önler.</summary>
    [ConcurrencyCheck]
    public Guid Version { get; set; } = Guid.NewGuid();

    public ICollection<ExamQuestion> Questions { get; set; } = [];
    public ICollection<ExamQuestionTopic> QuestionTopics { get; set; } = [];
    public ICollection<AnswerKey> AnswerKeys { get; set; } = [];
    public ICollection<StudentExamPaper> Papers { get; set; } = [];
}

/// <summary>Soru, doğru seçenek ve puan bilgisi (ExamQuestions). Onaylanan anahtardan üretilir.</summary>
public class ExamQuestion
{
    public int Id { get; set; }

    public int ExamId { get; set; }
    public Exam Exam { get; set; } = null!;

    /// <summary>Sorunun kitapçığı; tek türlü sınavda 'A'.</summary>
    public char Booklet { get; set; } = Booklets.First;

    /// <summary>Kitapçıktaki soru numarası.</summary>
    public int Number { get; set; }

    public char CorrectOption { get; set; }

    public double Points { get; set; }

    /// <summary>Soru iptal edildi; puana etkisi <see cref="Exam.CancelRule"/> ile belirlenir.</summary>
    public bool IsCancelled { get; set; }

    /// <summary>İleride akreditasyon raporları için: sorunun ilişkili olduğu ders öğrenme çıktısı (ÖÇ1, ÖÇ2...).</summary>
    [MaxLength(20)]
    public string? LearningOutcome { get; set; }
}

/// <summary>
/// Okutulan cevap anahtarı ve sürümü (AnswerKeys). Her yeniden okutma yeni sürüm oluşturur;
/// yalnızca onaylanmış sürüm değerlendirmede kullanılır.
/// </summary>
public class AnswerKey
{
    public int Id { get; set; }

    public int ExamId { get; set; }
    public Exam Exam { get; set; } = null!;

    /// <summary>Sınav içinde artan sürüm (bütün kitapçıklar için ortak sayaç).</summary>
    public int Version { get; set; }

    /// <summary>Anahtarın ait olduğu kitapçık; tek türlü sınavda 'A'.</summary>
    public char Booklet { get; set; } = Booklets.First;

    /// <summary>Soru sırasına göre doğru cevaplar, ör. "ABCDEABCDE".</summary>
    [Required, MaxLength(500)]
    public string Answers { get; set; } = string.Empty;

    public bool IsApproved { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [MaxLength(450)]
    public string? CreatedById { get; set; }

    public DateTime? ApprovedAt { get; set; }

    [MaxLength(450)]
    public string? ApprovedById { get; set; }
}

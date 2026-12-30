using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>
/// Word'den yapıştırılan sorularla hazırlanan sınav kâğıdı (WordPapers). Sınavın kâğıt türü <see cref="SheetType.WordKagidi"/>
/// ise vardır. Yapıştırılan içerik olduğu gibi saklanır; sorular, şıklar ve kâğıt her seferinde ondan üretilir.
/// </summary>
public class WordPaper
{
    /// <summary>Sınavın kimliği (bir sınavın en çok bir kâğıdı olur).</summary>
    public int ExamId { get; set; }
    public Exam Exam { get; set; } = null!;

    /// <summary>Yapıştırılan yazı: paragraflar, tablolar, resimlerin dosya adları (JSON).</summary>
    [Required]
    public string ContentJson { get; set; } = "[]";

    /// <summary>Öğretmenin ekranda elle seçtiği doğru şıklar (JSON). Yazıdaki cevap anahtarından önce gelir.</summary>
    [Required]
    public string PicksJson { get; set; } = "[]";

    /// <summary>Soruların kaç sütuna dizildiği: 1 veya 2.</summary>
    public int Columns { get; set; } = 2;

    /// <summary>Son indirilen kâğıttaki soruların imzası; sorular sonradan değiştiyse kâğıdın yeniden basılması istenir.</summary>
    [MaxLength(8)]
    public string? PrintedRevision { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Aynı sınav iki pencerede açıksa eski içeriğin yenisinin üzerine yazılmasını önler.</summary>
    [ConcurrencyCheck]
    public Guid Version { get; set; } = Guid.NewGuid();
}

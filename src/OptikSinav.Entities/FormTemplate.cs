using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>
/// Kayıtlı optik form şablonu (FormTemplates): başka bir kurumun / yayınevinin optik formu. Boş formun fotoğrafından
/// düzleştirilmiş görüntü saklanır; kullanıcı bu görüntü üzerinde cevap / numara / ad alanlarını işaretler.
/// Sınav oluştururken şablon seçilir ve kâğıtlar bu şablona göre okunur.
/// </summary>
public class FormTemplate
{
    public int Id { get; set; }

    /// <summary>Şablonu tanıtan öğretim elemanının kurumu; şablon başka kurumda görünmez.</summary>
    public int? InstitutionId { get; set; }
    public Institution? Institution { get; set; }

    [Required, MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? Description { get; set; }

    /// <summary>Şablon tanımı (OmrTemplate JSON): dayanak noktaları, mürekkep kanalı, alanlar ve yuvarlak konumları.</summary>
    [Required]
    public string TemplateJson { get; set; } = "{}";

    /// <summary>Düzleştirilmiş boş form görüntüsünün depodaki göreli yolu.</summary>
    [Required, MaxLength(300)]
    public string ImagePath { get; set; } = string.Empty;

    /// <summary>Hesaplanmış özet (listeleme için): toplam soru ve şık sayısı. Alanlar kaydedilince güncellenir.</summary>
    public int QuestionCount { get; set; }
    public int OptionCount { get; set; }

    /// <summary>Pasif şablon yeni sınavlarda seçilemez; eski sınavlar kullanmaya devam eder.</summary>
    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    [MaxLength(450)]
    public string? CreatedById { get; set; }

    public ICollection<Exam> Exams { get; set; } = [];

    /// <summary>Okumaya hazır mı (en az bir cevap alanı tanımlı).</summary>
    public bool IsReady => QuestionCount > 0;
}

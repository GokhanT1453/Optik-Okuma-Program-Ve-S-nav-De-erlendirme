using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>Her okuma işleminin ham kaydı: kaynak, güven düzeyi ve görüntü referansı (ScanRecords).</summary>
public class ScanRecord
{
    public long Id { get; set; }

    public int ExamId { get; set; }

    public int? PaperId { get; set; }

    public int? AnswerKeyId { get; set; }

    public ScanKind Kind { get; set; }

    public ScanSource Source { get; set; }

    /// <summary>Okunan ham veri (numara | ad | cevaplar).</summary>
    [MaxLength(1000)]
    public string RawData { get; set; } = string.Empty;

    /// <summary>OMR/OCR güven skoru (0-1). Manuel girişte null.</summary>
    public double? Confidence { get; set; }

    /// <summary>Mobil istemciden yüklenen görüntünün depolama yolu (ileriki aşama).</summary>
    [MaxLength(300)]
    public string? ImagePath { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [MaxLength(450)]
    public string? CreatedById { get; set; }
}

/// <summary>İşlem geçmişi (AuditLogs): kim, ne zaman, hangi kayıt üzerinde ne yaptı.</summary>
public class AuditLog
{
    public long Id { get; set; }

    /// <summary>İşlemin yapıldığı kurum; kaydı o kurumun yöneticisi görür. Kurumunu henüz seçmemiş yöneticide boştur.</summary>
    public int? InstitutionId { get; set; }

    [MaxLength(450)]
    public string? UserId { get; set; }

    [MaxLength(256)]
    public string UserName { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Action { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string EntityName { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? EntityId { get; set; }

    [MaxLength(2000)]
    public string? Details { get; set; }

    [MaxLength(64)]
    public string? IpAddress { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

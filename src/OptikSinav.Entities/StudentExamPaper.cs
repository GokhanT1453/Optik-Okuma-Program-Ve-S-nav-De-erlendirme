using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>
/// Okutulan öğrenci cevap kâğıdı (StudentExamPapers). Okuma sırasında ara kayıt olarak hemen saklanır;
/// böylece bağlantı kesilse veya uygulama kapansa da veri kaybolmaz. Onaylanmamış veriler kesin sonuç sayılmaz.
/// </summary>
public class StudentExamPaper
{
    public int Id { get; set; }

    public int ExamId { get; set; }
    public Exam Exam { get; set; } = null!;

    /// <summary>Öğrenci eşleştirmesi; numara/ad okunamadıysa kullanıcı düzeltene kadar null kalır.</summary>
    public int? StudentId { get; set; }
    public Student? Student { get; set; }

    /// <summary>Kâğıttan OCR ile okunan öğrenci numarası (okunamayan karakterler '?' ile gelir).</summary>
    [MaxLength(20)]
    public string? ReadStudentNumber { get; set; }

    /// <summary>Kâğıttan OCR ile okunan ad-soyad (el yazısı okunamadıysa boş veya '?' içerir).</summary>
    [MaxLength(100)]
    public string? ReadStudentName { get; set; }

    /// <summary>Kâğıdın kitapçık türü. Tek türlü sınavda null; çok türlü sınavda null ise tür okunamamıştır.</summary>
    public char? Booklet { get; set; }

    /// <summary>Toplu okutulan görüntünün özeti (SHA-256): aynı dosya yeniden seçilirse ikinci kez kaydedilmez.</summary>
    [MaxLength(64)]
    public string? SourceHash { get; set; }

    /// <summary>OMR ile okunan ham cevap dizisi, ör. "AB-*C?". '-' boş, '*' çoklu işaret, '?' belirsiz.</summary>
    [Required, MaxLength(500)]
    public string RawAnswers { get; set; } = string.Empty;

    public PaperStatus Status { get; set; }

    /// <summary>Kontrol gerekçesi (ör. "Ad-soyad okunamadı", "3 soruda belirsiz işaret").</summary>
    [MaxLength(500)]
    public string? ReviewReason { get; set; }

    public DateTime ScannedAt { get; set; } = DateTime.UtcNow;

    [MaxLength(450)]
    public string? ScannedById { get; set; }

    public DateTime? ReviewedAt { get; set; }

    [MaxLength(450)]
    public string? ReviewedById { get; set; }

    public ICollection<StudentAnswer> Answers { get; set; } = [];
    public ExamResult? Result { get; set; }
}

/// <summary>
/// Öğrencinin soru bazlı cevabı (StudentAnswers). Verilen cevap ile doğru cevap birlikte saklanır;
/// böylece soru bazlı başarı analizi yapılabilir.
/// </summary>
public class StudentAnswer
{
    public long Id { get; set; }

    public int PaperId { get; set; }
    public StudentExamPaper Paper { get; set; } = null!;

    public int QuestionNumber { get; set; }

    /// <summary>İşaretlenen seçenek; boş veya çoklu işarette null.</summary>
    public char? GivenOption { get; set; }

    public char CorrectOption { get; set; }

    public AnswerEvaluation Evaluation { get; set; }
}

/// <summary>Doğru, yanlış, boş ve puan bilgileri (ExamResults). Kâğıt başına bir sonuç.</summary>
public class ExamResult
{
    public int Id { get; set; }

    public int PaperId { get; set; }
    public StudentExamPaper Paper { get; set; } = null!;

    public int ExamId { get; set; }

    public int CorrectCount { get; set; }
    public int WrongCount { get; set; }
    public int BlankCount { get; set; }

    public double Net { get; set; }
    public double Score { get; set; }

    /// <summary>Sınav kesinleştirildiğinde true olur; kesinleşmemiş sonuçlar resmî kabul edilmez.</summary>
    public bool IsFinal { get; set; }

    public DateTime CalculatedAt { get; set; } = DateTime.UtcNow;
}

using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>
/// Öğrenci bilgileri (Students). Kâğıttan OCR ile okunan numara/ad-soyad ile eşleştirilir;
/// sistemde olmayan bir numara okunursa kayıt otomatik oluşturulur. Öğretim elemanı öğrencileri dersin listesine
/// elle veya Excel'den de ekler (<see cref="CourseStudent"/>).
/// </summary>
public class Student
{
    public int Id { get; set; }

    /// <summary>Öğrencinin kurumu. Numara yalnızca kurum içinde tektir: iki üniversitede aynı numara iki ayrı öğrencidir.</summary>
    public int? InstitutionId { get; set; }
    public Institution? Institution { get; set; }

    [Required, MaxLength(20)]
    public string StudentNumber { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string FullName { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<StudentExamPaper> Papers { get; set; } = [];
    public ICollection<CourseStudent> Courses { get; set; } = [];

    /// <summary>Öğrencinin giriş hesabı; açılmadıysa null.</summary>
    public ApplicationUser? Account { get; set; }
}

using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>Ders bilgileri (Courses). Okutma işleminden önce kullanıcı tarafından girilir.</summary>
public class Course
{
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Örn. "2026-2027 Güz".</summary>
    [Required, MaxLength(30)]
    public string Term { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? Description { get; set; }

    /// <summary>Dersi ekleyen yöneticinin kurumu.</summary>
    public int? InstitutionId { get; set; }
    public Institution? Institution { get; set; }

    /// <summary>Dersin bölümü; sınav adı kurum ve bölüm adından oluşturulur. Boş olabilir.</summary>
    public int? DepartmentId { get; set; }
    public Department? Department { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [MaxLength(450)]
    public string? CreatedById { get; set; }

    public ICollection<CourseAssignment> Assignments { get; set; } = [];
    public ICollection<Exam> Exams { get; set; } = [];
    public ICollection<CourseTopic> Topics { get; set; } = [];
    public ICollection<CourseStudent> Students { get; set; } = [];
}

/// <summary>
/// Ders ↔ yetkili kullanıcı eşleşmesi (CourseAssignments).
/// Yetkilendirmede yalnızca role değil, kullanıcının ilgili derse atanmış olmasına da bakılır.
/// </summary>
public class CourseAssignment
{
    public int Id { get; set; }

    public int CourseId { get; set; }
    public Course Course { get; set; } = null!;

    [Required, MaxLength(450)]
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
}

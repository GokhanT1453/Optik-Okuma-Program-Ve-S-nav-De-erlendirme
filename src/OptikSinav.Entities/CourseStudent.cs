using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>
/// Öğretim elemanının dersteki öğrenci listesi (CourseStudents). Aynı derse atanan iki öğretim elemanının listeleri ayrıdır.
/// Şube listeye aittir; öğrencinin numarası ve adı <see cref="Entities.Student"/> kaydındadır, kurumda ortaktır.
/// </summary>
public class CourseStudent
{
    public const int MaxSectionLength = 20;

    public int Id { get; set; }

    public int CourseId { get; set; }
    public Course Course { get; set; } = null!;

    public int StudentId { get; set; }
    public Student Student { get; set; } = null!;

    /// <summary>Listenin sahibi olan öğretim elemanı. Boşsa (eski kayıt) dersin bütün öğretim elemanları görür.</summary>
    [MaxLength(450)]
    public string? OwnerId { get; set; }

    [MaxLength(MaxSectionLength)]
    public string? Section { get; set; }

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

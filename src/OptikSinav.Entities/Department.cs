using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>
/// Üniversite + bölüm/program (Departments). Bölüm ders formunda listeden seçilir, üniversite yöneticinin kurumundan gelir;
/// listede olmayan bir bölüm seçildiğinde ilk kayıtta otomatik oluşur.
/// </summary>
public class Department
{
    public int Id { get; set; }

    /// <summary>Kurumun adı, örn. "Manisa Celal Bayar Üniversitesi" (<see cref="Institution.Name"/> ile birlikte değişir).</summary>
    [Required, MaxLength(150)]
    public string University { get; set; } = string.Empty;

    /// <summary>Örn. "Bilgisayar Programcılığı".</summary>
    [Required, MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Course> Courses { get; set; } = [];
}

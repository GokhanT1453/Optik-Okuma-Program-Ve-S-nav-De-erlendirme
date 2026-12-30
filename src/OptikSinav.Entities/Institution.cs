using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>
/// Kurum (Institutions), örn. bir üniversite. Kullanıcılar, dersler, öğrenciler ve optik şablonları bir kuruma aittir;
/// yönetici yalnızca kendi kurumunu görür. Kurumunu, hesabıyla ilk girişinde kendisi seçer.
/// </summary>
public class Institution
{
    public const int MaxNameLength = 150;

    public int Id { get; set; }

    /// <summary>Sınav adlarının başında yazan ad. Bölümlerin üniversite adı (<see cref="Department.University"/>) bununla aynıdır.</summary>
    [Required, MaxLength(MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

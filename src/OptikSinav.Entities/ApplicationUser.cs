using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace OptikSinav.Entities;

/// <summary>
/// Sistem kullanıcısı (Users tablosu). Parola hash'i, e-posta, kilitlenme sayaçları vb. IdentityUser'dan gelir.
/// </summary>
public class ApplicationUser : IdentityUser
{
    [Required, MaxLength(100)]
    public string FullName { get; set; } = string.Empty;

    /// <summary>Pasif kullanıcı parolası doğru olsa bile giriş yapamaz.</summary>
    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? LastLoginAt { get; set; }

    /// <summary>İsteğe bağlı; yalnızca şifrede doğum yılının geçmesini engellemek için kullanılır, başka yerde gösterilmez.</summary>
    public int? BirthYear { get; set; }

    /// <summary>Öğrenci hesabının bağlı olduğu öğrenci; diğer rollerde null.</summary>
    public int? StudentId { get; set; }
    public Student? Student { get; set; }

    /// <summary>
    /// Kullanıcının kurumu. Hesabı açan yöneticininkiyle aynıdır; yönetici hesabında ise boş başlar, yönetici ilk girişinde
    /// kendisi seçer.
    /// </summary>
    public int? InstitutionId { get; set; }
    public Institution? Institution { get; set; }

    /// <summary>Yöneticinin katılmak istediği, kendi yöneticisi olan kurum. O kurumun yöneticisi onaylayınca boşalır.</summary>
    public int? RequestedInstitutionId { get; set; }

    /// <summary>
    /// Yönetici hesabını açan kurum. Yeni yönetici kendi kurumunu seçene kadar hesabını o kurumun yöneticisi görür; şifresini
    /// yanlış yazdıysa düzeltebilir.
    /// </summary>
    public int? HostInstitutionId { get; set; }

    /// <summary>
    /// Hesabın şifresi geçicidir (sistem verdi). Sahibi kendi şifresini belirleyene kadar şifre değiştirme sayfasından başka
    /// hiçbir sayfa ve API açılmaz.
    /// </summary>
    public bool HasFirstPassword { get; set; }

    public ICollection<CourseAssignment> CourseAssignments { get; set; } = [];
}

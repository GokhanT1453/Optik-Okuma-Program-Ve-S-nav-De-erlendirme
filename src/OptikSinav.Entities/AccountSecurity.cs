using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>
/// Kullanıcının kullandığı şifrelerin özetleri (PasswordHistory). Son üçü tutulur, bunlardan biri yeniden seçilemez. Kaydı
/// veritabanı katmanı, şifre özeti her değiştiğinde kendisi ekler.
/// </summary>
public class UsedPassword
{
    /// <summary>Kaç şifre geriye bakılır; şimdiki şifre de buna dahildir.</summary>
    public const int Kept = 3;

    public long Id { get; set; }

    [Required, MaxLength(450)]
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    [Required, MaxLength(500)]
    public string PasswordHash { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// "Şifremi unuttum" istekleri (PasswordResetRequests). Bağlantıdaki anahtarın kendisi değil SHA-256 özeti saklanır: tabloyu
/// gören biri şifre yenileyemez. İstek sınırı da bu kayıtlar sayılarak uygulanır.
/// </summary>
public class PasswordResetRequest
{
    public long Id { get; set; }

    /// <summary>Bağlantı gönderilen hesap. Eşleşen hesap yoksa veya hesabın sınırı dolduysa null: istek yalnızca adresin sınırına sayılır.</summary>
    [MaxLength(450)]
    public string? UserId { get; set; }
    public ApplicationUser? User { get; set; }

    [MaxLength(64)]
    public string? TokenHash { get; set; }

    [MaxLength(64)]
    public string IpAddress { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    /// <summary>Şifre bu bağlantıyla değişti; bağlantı bir daha kullanılamaz.</summary>
    public DateTime? UsedAt { get; set; }

    /// <summary>Kullanılmadan geçersiz oldu: yeni bağlantı istendi veya e-posta gönderilemedi.</summary>
    public DateTime? CancelledAt { get; set; }
}

/// <summary>
/// Açılan oturumlar (UserSessions). Tarayıcıdaki çerez ve telefondaki anahtar bu kayda bağlıdır; son işlemin üzerinden süre
/// geçince oturum, uygulama kapatılıp açılsa da sunucuda biter.
/// </summary>
public class UserSession
{
    /// <summary>Rastgele üretilir.</summary>
    [Key, MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Required, MaxLength(450)]
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    public SessionKind Kind { get; set; }

    [MaxLength(64)]
    public string? IpAddress { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime LastActivityAt { get; set; }

    public DateTime? EndedAt { get; set; }

    public SessionEnd? EndReason { get; set; }
}

/// <summary>Şifre yenileme bağlantısını gönderen e-posta hesabı (MailSettings); tek satırdır, sistemin sahibi girer.</summary>
public class MailSettings
{
    public const int OnlyId = 1;

    public int Id { get; set; } = OnlyId;

    /// <summary>Giden posta sunucusu, örn. smtp.gmail.com.</summary>
    [Required, MaxLength(200)]
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 587;

    /// <summary>Hem sunucuya giriş adı hem gönderen adresi.</summary>
    [Required, MaxLength(256)]
    public string Account { get; set; } = string.Empty;

    /// <summary>Hesabın şifrelenmiş uygulama şifresi; veritabanının kopyasını alan biri okuyamaz.</summary>
    [Required, MaxLength(2000)]
    public string ProtectedPassword { get; set; } = string.Empty;

    /// <summary>Bağlantının başındaki site adresi. İstekten alınmaz: sahte bir adresle istek gönderen, kurbana kendi sitesinin bağlantısını yollatabilirdi.</summary>
    [Required, MaxLength(300)]
    public string SiteAddress { get; set; } = string.Empty;

    public DateTime UpdatedAt { get; set; }
}

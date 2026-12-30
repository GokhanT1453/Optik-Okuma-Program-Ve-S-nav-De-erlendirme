using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>
/// İşlem geçmişi kaydı. Log satırı bağlama EKLENİR ama kaydedilmez; çağıran işlemin SaveChanges'i ile
/// aynı anda yazılır. Böylece işlem başarısız olursa log da yazılmaz (atomik). Kayda kurum da yazılır: her yönetici
/// yalnızca kendi kurumunun kayıtlarını görür.
/// </summary>
public class AuditService(ApplicationDbContext db, CourseAccessService access, ICurrentUser current)
{
    public const int PageSize = 50;

    private readonly Dictionary<string, int?> _institutions = [];

    /// <param name="institutionId">Kayıt, işlemi yapanın kurumundan başka bir kuruma yazılacaksa.</param>
    public void Add(string action, string entityName, object? entityId, string? details = null, int? institutionId = null)
    {
        var userId = current.Id;
        db.AuditLogs.Add(new AuditLog
        {
            // Giriş kaydında kullanıcı henüz oturum açmış sayılmaz; kurumu, giren hesaptan bulunur.
            InstitutionId = institutionId ?? InstitutionOf(userId ?? (entityName == nameof(ApplicationUser) ? entityId?.ToString() : null)),
            UserId = userId,
            UserName = current.Name ?? "Sistem",
            Action = action,
            EntityName = entityName,
            EntityId = entityId?.ToString(),
            Details = details is { Length: > 2000 } ? details[..2000] : details,
            IpAddress = current.IpAddress
        });
    }

    /// <summary>Yöneticinin kurumundaki kayıtlar, yeniden eskiye.</summary>
    /// <param name="search">Kullanıcı adında, işlemde ve ayrıntıda aranır.</param>
    /// <param name="page">1'den başlar.</param>
    public async Task<(List<AuditLog> Logs, bool HasNext)> SearchAsync(ClaimsPrincipal admin, string? search, int page)
    {
        var query = access.AuditLogs(admin).AsNoTracking();
        if (search?.Trim() is { Length: > 0 } term)
            query = query.Where(l => l.UserName.Contains(term) || l.Action.Contains(term) || (l.Details != null && l.Details.Contains(term)));
        var hasNext = await query.CountAsync() > page * PageSize;
        return (await query.OrderByDescending(l => l.Id).Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(), hasNext);
    }

    /// <summary>Kurumunu henüz seçmemiş yöneticide, hesabını açan kurum.</summary>
    private int? InstitutionOf(string? userId)
    {
        if (userId is null) return null;
        if (_institutions.TryGetValue(userId, out var known)) return known;
        return _institutions[userId] = db.Users.Where(u => u.Id == userId).Select(u => u.InstitutionId ?? u.HostInstitutionId).FirstOrDefault();
    }
}

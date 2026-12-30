using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Açık bir oturum.</summary>
/// <param name="Left">Bu süre içinde işlem yapılmazsa oturum kapanır.</param>
/// <param name="MustChangePassword">Hesabın şifresi geçici; sahibi kendi şifresini belirlemeden devam edemez.</param>
public sealed record SessionState(string Id, string UserId, TimeSpan Left, bool MustChangePassword);

/// <summary>
/// Oturumların sunucudaki kaydı. Süreyi tarayıcı veya telefon değil sunucu tutar: 15 dakika işlem yapılmayan oturum, uygulama
/// kapatılıp açılsa da, elinde hâlâ geçerli bir çerez veya anahtar olsa da biter.
/// </summary>
public class SessionService(ApplicationDbContext db, TimeProvider time, ICurrentUser current)
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(90);

    /// <summary>Son işlem zamanı en sık bu aralıkla yazılır; art arda gelen isteklerin her biri veritabanına yazmasın.</summary>
    private static readonly TimeSpan WriteEvery = TimeSpan.FromSeconds(5);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <returns>Çereze veya telefonun anahtarına konacak oturum numarası.</returns>
    public async Task<string> StartAsync(ApplicationUser user, SessionKind kind)
    {
        var now = Now;
        var old = now - KeepFor;
        await db.UserSessions.Where(s => s.LastActivityAt < old).ExecuteDeleteAsync();
        var session = new UserSession { Id = RandomNumberGenerator.GetHexString(32, lowercase: true), UserId = user.Id, Kind = kind, IpAddress = current.IpAddress, CreatedAt = now, LastActivityAt = now };
        db.UserSessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    /// <param name="activity">İstek kullanıcının işlemi mi? Kalan süreyi soran istek süreyi uzatmaz.</param>
    /// <returns>Oturum kapalıysa State null; işlem yapılmadığı için kapandıysa Idle true.</returns>
    public async Task<(SessionState? State, bool Idle)> CheckAsync(string? id, bool activity = true)
    {
        if (id is null) return (null, false);
        var now = Now;
        var session = await db.UserSessions.Where(s => s.Id == id)
            .Select(s => new { s.UserId, s.LastActivityAt, s.EndedAt, s.EndReason, s.User.IsActive, s.User.HasFirstPassword }).SingleOrDefaultAsync();
        if (session is null || session.EndedAt is not null || !session.IsActive) return (null, session?.EndReason == SessionEnd.IslemYapilmadi);

        var last = session.LastActivityAt;
        if (now - last >= IdleLimit)
        {
            await EndAsync(id, SessionEnd.IslemYapilmadi);
            return (null, true);
        }
        if (activity && now - last >= WriteEvery)
        {
            await db.UserSessions.Where(s => s.Id == id && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActivityAt, now));
            last = now;
        }
        return (new SessionState(id, session.UserId, last + IdleLimit - now, session.HasFirstPassword), false);
    }

    public Task EndAsync(string id, SessionEnd reason) => EndAsync(db.UserSessions.Where(s => s.Id == id), reason);

    /// <summary>Kullanıcının bütün cihazlardaki oturumlarını hemen kapatır.</summary>
    /// <param name="except">Açık kalacak oturum.</param>
    public Task EndAllAsync(string userId, SessionEnd reason, string? except = null) =>
        EndAsync(db.UserSessions.Where(s => s.UserId == userId && s.Id != except), reason);

    private Task EndAsync(IQueryable<UserSession> sessions, SessionEnd reason)
    {
        var now = Now;
        return sessions.Where(s => s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now).SetProperty(x => x.EndReason, reason));
    }
}

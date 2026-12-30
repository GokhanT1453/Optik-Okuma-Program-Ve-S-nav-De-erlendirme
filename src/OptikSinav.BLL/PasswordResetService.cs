using OptikSinav.Helpers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

public enum ResetAnswer
{
    /// <summary>Hesap varsa bağlantı gönderildi. Hesabın olup olmadığı isteyene söylenmez.</summary>
    Accepted,

    /// <summary>Aynı adresten çok sık istek geldi.</summary>
    TooMany,
    MailFailed,

    /// <summary>Bu sistemde e-posta ayarlanmamış.</summary>
    NotConfigured
}

/// <summary>
/// Şifresini unutan kullanıcının e-postasına tek kullanımlık bağlantı gönderilmesi ve o bağlantıyla yeni şifre belirlenmesi.
/// </summary>
public class PasswordResetService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    MailService mail,
    MailHealth health,
    MailOptions options,
    SessionService sessions,
    AuditService audit,
    TimeProvider time,
    ICurrentUser current)
{
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(30);

    /// <summary>Hem bir hesap hem bir ağ adresi için: bu sürede en çok bu kadar istek.</summary>
    private static readonly (TimeSpan Window, int Count)[] Limits = [(TimeSpan.FromSeconds(60), 1), (TimeSpan.FromMinutes(15), 3), (TimeSpan.FromHours(24), 10)];

    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    /// <summary>Aynı anda gelen istekler sınırı birlikte geçemesin.</summary>
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <param name="account">Kullanıcı adı veya e-posta.</param>
    /// <param name="localAddress">Sitenin bu bilgisayardaki adresi (bkz. <see cref="MailService.SenderAsync"/>).</param>
    public async Task<ResetAnswer> RequestAsync(string account, string localAddress)
    {
        if (await mail.SenderAsync(localAddress) is not { } sender) return ResetAnswer.NotConfigured;

        // Yanıt hep aynı sürede verilir: e-posta göndermenin aldığı zamandan hesabın var olduğu anlaşılmasın.
        var answer = Task.Delay(options.ResponseTime);
        var (accepted, request, token) = await RecordAsync(account.Trim());
        if (!accepted) return ResetAnswer.TooMany;

        var failed = health.IsFailing;
        if (request?.User is { } user)
        {
            var sending = sender.SendAsync(user.Email!, "Şifre yenileme bağlantısı", $"""
                Merhaba {user.FullName},

                Optik Sınav hesabınız ({user.UserName}) için yeni şifre istendi. Yeni şifrenizi belirlemek için bu bağlantıyı açın:

                {sender.SiteAddress}/Account/ResetPassword?token={token}

                Bağlantı {LinkLifetime.TotalMinutes:0} dakika geçerlidir ve bir kez kullanılabilir.
                Bunu siz istemediyseniz bir şey yapmanız gerekmez; şifreniz değişmedi.
                """);
            await Task.WhenAny(sending, answer);
            failed = sending.IsCompleted && await sending is not null;
            if (failed)
            {
                request.CancelledAt = Now;
                await db.SaveChangesAsync();
            }
        }
        await answer;
        return failed ? ResetAnswer.MailFailed : ResetAnswer.Accepted;
    }

    /// <summary>İsteği kaydeder; sınır, bu kayıtlar sayılarak uygulanır.</summary>
    /// <returns>Adresin sınırı dolduysa Accepted false. Bağlantı gönderilecek hesap yoksa Request.User ve Token null.</returns>
    private async Task<(bool Accepted, PasswordResetRequest? Request, string? Token)> RecordAsync(string account)
    {
        await OneAtATime.WaitAsync();
        try
        {
            var now = Now;
            var old = now - KeepFor;
            await db.PasswordResetRequests.Where(r => r.CreatedAt < old).ExecuteDeleteAsync();
            var address = current.IpAddress ?? "";
            if (await IsOverLimitAsync(db.PasswordResetRequests.Where(r => r.IpAddress == address), now)) return (false, null, null);

            var user = account.Contains('@') ? await users.FindByEmailAsync(account) : await users.FindByNameAsync(account);
            if (user is not { IsActive: true, Email.Length: > 0 } || await IsOverLimitAsync(db.PasswordResetRequests.Where(r => r.UserId == user.Id), now)) user = null;

            var request = new PasswordResetRequest { IpAddress = address, CreatedAt = now, ExpiresAt = now + LinkLifetime };
            string? token = null;
            if (user is not null)
            {
                await db.PasswordResetRequests.Where(r => r.UserId == user.Id && r.UsedAt == null && r.CancelledAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.CancelledAt, now)); // yalnızca en son bağlantı geçerlidir
                token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
                (request.User, request.TokenHash) = (user, HashOf(token));
                audit.Add("SifreYenilemeIstendi", nameof(ApplicationUser), user.Id, user.UserName);
            }
            db.PasswordResetRequests.Add(request);
            await db.SaveChangesAsync();
            return (true, request, token);
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    private static async Task<bool> IsOverLimitAsync(IQueryable<PasswordResetRequest> requests, DateTime now)
    {
        var since = now - Limits.Max(l => l.Window);
        var times = await requests.Where(r => r.CreatedAt > since).Select(r => r.CreatedAt).ToListAsync();
        return Limits.Any(l => times.Count(t => t > now - l.Window) >= l.Count);
    }

    /// <summary>Bağlantı hâlâ geçerli mi?</summary>
    public Task<bool> IsValidAsync(string? token) => token is null ? Task.FromResult(false) : Valid(token).AnyAsync();

    /// <summary>
    /// Yeni şifreyi kaydeder. Bağlantı bir daha kullanılamaz, hesabın bütün cihazlardaki oturumları kapanır, hatalı
    /// denemeler yüzünden konmuş kilit kalkar.
    /// </summary>
    /// <returns>Yeni şifrenin hataları; değiştiyse boş; bağlantı geçersizse null.</returns>
    public async Task<IReadOnlyList<string>?> ResetAsync(string token, string newPassword)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = await Valid(token).Select(r => r.User!).SingleOrDefaultAsync();
        var now = Now;
        if (user is null || await Valid(token).ExecuteUpdateAsync(s => s.SetProperty(r => r.UsedAt, now)) == 0) return null; // aynı anda ikinci kez kullanılamaz

        var result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), newPassword);
        if (!result.Succeeded) return [.. result.Errors.Select(IdentityErrors.Translate)]; // işlem geri alınır, bağlantı geçerli kalır

        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        user.HasFirstPassword = false;
        audit.Add("SifreEpostaylaYenilendi", nameof(ApplicationUser), user.Id, user.UserName);
        await db.SaveChangesAsync();
        await sessions.EndAllAsync(user.Id, SessionEnd.SifreDegisti);
        await transaction.CommitAsync();
        return [];
    }

    private IQueryable<PasswordResetRequest> Valid(string token)
    {
        var (hash, now) = (HashOf(token), Now);
        return db.PasswordResetRequests.Where(r => r.TokenHash == hash && r.UsedAt == null && r.CancelledAt == null && r.ExpiresAt > now && r.User!.IsActive);
    }

    private static string HashOf(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

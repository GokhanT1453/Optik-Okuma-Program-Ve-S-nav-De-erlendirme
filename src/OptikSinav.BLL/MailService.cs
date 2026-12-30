using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OptikSinav.Entities;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>E-posta ayarları formunda girilenler.</summary>
/// <param name="Password">Boşsa kayıtlı şifre kalır.</param>
public sealed record MailInput(string Host, int Port, string Account, string? Password, string SiteAddress);

/// <summary>E-postanın gittiği yer (appsettings: "Mail").</summary>
/// <param name="PickupFolder">Verilirse e-posta gönderilmez, bu klasöre metin dosyası olarak yazılır (deneme paketi ve testler).</param>
/// <param name="ResponseTime">Şifre yenileme isteğinin yanıt süresi; hesap olsa da olmasa da aynıdır.</param>
public sealed record MailOptions(string? PickupFolder, TimeSpan ResponseTime);

/// <summary>Son gönderim başarısız mıydı? İstekler arasında paylaşılır.</summary>
public class MailHealth
{
    private static readonly TimeSpan RememberFor = TimeSpan.FromHours(1);
    private DateTime? _failedAt;

    public bool IsFailing => _failedAt is { } at && DateTime.UtcNow - at < RememberFor;
    public void Report(bool sent) => _failedAt = sent ? null : DateTime.UtcNow;
}

/// <summary>E-posta gönderen hesabın ayarları. Uygulama şifresini yalnızca sistemin sahibi girer, bir daha gösterilmez.</summary>
public class MailService(ApplicationDbContext db, MailOptions options, ISecretProtector secrets, MailHealth health, AuditService audit, TimeProvider time, ILogger<MailService> logger)
{
    /// <summary>E-postalar bu klasöre yazılıyor; gerçekten gönderiliyorsa null.</summary>
    public string? PickupFolder => options.PickupFolder;

    public Task<MailSettings?> SettingsAsync() => db.MailSettings.AsNoTracking().SingleOrDefaultAsync();

    /// <summary>Şifre yenileme bağlantısı gönderilebilir mi?</summary>
    public async Task<bool> IsReadyAsync() => options.PickupFolder is not null || await db.MailSettings.AnyAsync();

    /// <param name="localAddress">Sitenin bu bilgisayardaki adresi; dosyaya yazılan bağlantılarda kullanılır.</param>
    /// <returns>Ayar yoksa veya kayıtlı şifre artık çözülemiyorsa null.</returns>
    public async Task<MailSender?> SenderAsync(string localAddress)
    {
        if (options.PickupFolder is { } folder) return new MailSender(folder, localAddress, health, logger);
        if (await SettingsAsync() is not { } settings) return null;
        if (secrets.Unprotect(settings.ProtectedPassword) is { } password) return new MailSender(settings, password, health, logger);
        logger.LogError("Kayıtlı e-posta şifresi çözülemedi; E-posta Ayarları sayfasından yeniden girilmeli.");
        return null;
    }

    public async Task<SaveResult> SaveAsync(MailInput input)
    {
        var settings = await db.MailSettings.SingleOrDefaultAsync();
        var (host, account, site) = (input.Host.Trim(), input.Account.Trim(), input.SiteAddress.Trim().TrimEnd('/'));
        var password = string.Concat((input.Password ?? "").Where(c => !char.IsWhiteSpace(c))); // Google dörder harf arasına boşluk koyar
        var errors = new List<FieldError>();
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown) errors.Add(new(nameof(input.Host), "Sunucu adresi geçersiz. Örnek: smtp.gmail.com"));
        if (input.Port is < 1 or > 65535) errors.Add(new(nameof(input.Port), "Kapı 1-65535 arasında olmalı; çoğu sunucuda 587'dir."));
        if (!new EmailAddressAttribute().IsValid(account)) errors.Add(new(nameof(input.Account), "Geçerli bir e-posta adresi yazın."));
        if (!IsSiteAddress(site)) errors.Add(new(nameof(input.SiteAddress), "https:// ile başlayan site adresini yazın. Örnek: https://optik.ornek.edu.tr"));
        if (password.Length == 0 && (settings is null || settings.Account != account || settings.Host != host))
            errors.Add(new(nameof(input.Password), "Bu hesabın uygulama şifresini yazın."));
        if (errors.Count > 0) return SaveResult.Invalid(errors);

        if (settings is null) db.MailSettings.Add(settings = new MailSettings());
        (settings.Host, settings.Port, settings.Account, settings.SiteAddress, settings.UpdatedAt) = (host, input.Port, account, site, time.GetUtcNow().UtcDateTime);
        if (password.Length > 0) settings.ProtectedPassword = secrets.Protect(password);
        audit.Add("EpostaAyarlariKaydedildi", nameof(MailSettings), settings.Id, $"{account}, {host}:{input.Port}, {site}");
        await db.SaveChangesAsync();
        return OperationResult.Ok("E-posta ayarları kaydedildi. Doğru çalıştığını görmek için kendinize bir deneme e-postası gönderin.");
    }

    public async Task<OperationResult> RemoveAsync()
    {
        if (await db.MailSettings.SingleOrDefaultAsync() is not { } settings) return OperationResult.Ok("Kayıtlı bir e-posta ayarı yok.");
        db.MailSettings.Remove(settings);
        audit.Add("EpostaAyarlariSilindi", nameof(MailSettings), settings.Id, settings.Account);
        await db.SaveChangesAsync();
        return OperationResult.Ok("E-posta ayarları silindi. Şifresini unutanlara yeni şifreyi yine yönetici verir.");
    }

    /// <summary>Yönetici ayarların doğruluğunu kendi adresine göndererek görür.</summary>
    public async Task<OperationResult> TestAsync(ApplicationUser admin, string localAddress)
    {
        if (string.IsNullOrWhiteSpace(admin.Email)) return OperationResult.Fail("Hesabınızda e-posta adresi yok. Önce Hesabım sayfasından ekleyin.");
        if (await SenderAsync(localAddress) is not { } sender) return OperationResult.Fail("Önce ayarları kaydedin.");
        var problem = await sender.SendAsync(admin.Email, "Deneme e-postası", "Bu bir deneme e-postasıdır. Bunu okuyorsanız şifre yenileme bağlantıları da gönderilebilir.");
        return problem is null ? OperationResult.Ok($"Deneme e-postası {admin.Email} adresine gönderildi. Gelmediyse istenmeyen (spam) klasörüne bakın.")
            : OperationResult.Fail("Deneme e-postası gönderilemedi. " + problem);
    }

    /// <summary>Bağlantıdaki anahtar şifre değiştirebildiği için internette yalnızca https kabul edilir.</summary>
    private static bool IsSiteAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.UserInfo.Length == 0
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
}

/// <summary>Hazır bir gönderici; veritabanına bağlı değildir, istek bittikten sonra da çalışmasını tamamlayabilir.</summary>
public sealed class MailSender
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private readonly Func<string, string, string, Task> _send;
    private readonly MailHealth _health;
    private readonly ILogger _logger;

    /// <summary>Bağlantıların başına konan site adresi.</summary>
    public string SiteAddress { get; }

    /// <summary>E-postayı klasöre dosya olarak yazar.</summary>
    internal MailSender(string folder, string siteAddress, MailHealth health, ILogger logger)
    {
        (SiteAddress, _health, _logger) = (siteAddress.TrimEnd('/'), health, logger);
        _send = (to, subject, body) =>
        {
            Directory.CreateDirectory(folder);
            var now = DateTime.Now;
            File.WriteAllText(Path.Combine(folder, $"{now:yyyy-MM-dd HH.mm.ss.fff} {subject}.txt"),
                $"Kime: {to}\r\nKonu: {subject}\r\nTarih: {now:dd.MM.yyyy HH:mm}\r\n\r\n{body.ReplaceLineEndings("\r\n")}\r\n", new UTF8Encoding(true));
            return Task.CompletedTask;
        };
    }

    /// <summary>E-postayı SMTP sunucusuyla gönderir.</summary>
    internal MailSender(MailSettings settings, string password, MailHealth health, ILogger logger)
    {
        (SiteAddress, _health, _logger) = (settings.SiteAddress, health, logger);
        _send = async (to, subject, body) =>
        {
            using var client = new SmtpClient(settings.Host, settings.Port)
            {
                EnableSsl = settings.Host is not ("localhost" or "127.0.0.1"), // yalnızca bilgisayarın kendi içindeki sunucuya şifresiz bağlanılır
                Credentials = new NetworkCredential(settings.Account, password)
            };
            using var message = new MailMessage(new MailAddress(settings.Account, "Optik Sınav", Encoding.UTF8), new MailAddress(to))
            {
                Subject = subject, Body = body, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8
            };
            using var limit = new CancellationTokenSource(Limit);
            await client.SendMailAsync(message, limit.Token);
        };
    }

    /// <returns>Gönderildiyse null, gönderilemediyse nedeni. Ayrıntı günlüğe yazılır; e-postanın içeriği yazılmaz.</returns>
    public async Task<string?> SendAsync(string to, string subject, string body)
    {
        try
        {
            await _send(to, subject, body);
            _health.Report(sent: true);
            return null;
        }
        catch (Exception ex) when (ex is SmtpException or IOException or UnauthorizedAccessException or OperationCanceledException or FormatException)
        {
            _health.Report(sent: false);
            _logger.LogError(ex, "E-posta gönderilemedi: {Subject}", subject);
            return ex switch
            {
                SmtpException { StatusCode: SmtpStatusCode.MustIssueStartTlsFirst or (SmtpStatusCode)534 or (SmtpStatusCode)535 } => "Posta sunucusu hesabı veya uygulama şifresini kabul etmedi.",
                SmtpException { StatusCode: SmtpStatusCode.GeneralFailure } or OperationCanceledException => "Posta sunucusuna ulaşılamadı. İnternet bağlantısını, sunucu adresini ve kapıyı denetleyin.",
                FormatException => "Alıcının e-posta adresi geçersiz.",
                SmtpException => "Posta sunucusu e-postayı kabul etmedi: " + ex.Message,
                _ => "E-posta dosyası yazılamadı."
            };
        }
    }
}

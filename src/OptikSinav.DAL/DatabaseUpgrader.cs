using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace OptikSinav.DAL;

public static class DatabaseUpgrader
{
    /// <summary>Bekleyen veritabanı güncellemelerini uygular; dolu veritabanının önce yedeğini alır.</summary>
    public static async Task MigrateWithBackupAsync(ApplicationDbContext db, ILogger logger)
    {
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count == 0) return;

        var file = db.Database.IsSqlite() ? Path.GetFullPath(db.Database.GetDbConnection().DataSource) : null;
        if (file is not null && (await db.Database.GetAppliedMigrationsAsync()).Any())
        {
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(file)!, "yedekler")).FullName;
            var backup = Path.Combine(folder, $"guncelleme-oncesi-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            await db.Database.ExecuteSqlAsync($"VACUUM INTO {backup}");
            logger.LogInformation("Veritabanı güncellenmeden önce yedeklendi: {Backup}", backup);
        }
        await db.Database.MigrateAsync();
    }
}

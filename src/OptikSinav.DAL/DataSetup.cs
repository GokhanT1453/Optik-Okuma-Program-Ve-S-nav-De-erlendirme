using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace OptikSinav.DAL;

public static class DataSetup
{
    /// <summary>Veritabanı bağlamını kaydeder.</summary>
    /// <param name="provider">"Sqlite" veya "SqlServer" (appsettings: "Database:Provider").</param>
    public static IServiceCollection AddOptikSinavDatabase(this IServiceCollection services, string provider, string connectionString) =>
        provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)
            ? services.AddDbContext<ApplicationDbContext, SqlServerDbContext>(o => o.UseSqlServer(connectionString))
            : services.AddDbContext<ApplicationDbContext, SqliteDbContext>(o => o.UseSqlite(connectionString));
}

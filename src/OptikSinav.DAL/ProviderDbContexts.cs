using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OptikSinav.DAL;

// Veritabanı sağlayıcısı appsettings.json → "Database:Provider" ile seçilir (Sqlite | SqlServer).
// Her sağlayıcının migration'ları farklı SQL ürettiği için ayrı türetilmiş bağlam ve ayrı migration klasörü kullanılır:
//   Migrations/Sqlite     → SqliteDbContext
//   Migrations/SqlServer  → SqlServerDbContext

public sealed class SqliteDbContext(DbContextOptions<SqliteDbContext> options) : ApplicationDbContext(options);

public sealed class SqlServerDbContext(DbContextOptions<SqlServerDbContext> options) : ApplicationDbContext(options);

/// <summary>"dotnet ef" komutlarının tasarım zamanında bağlam oluşturabilmesi için.</summary>
public sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<SqliteDbContext>
{
    public SqliteDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqliteDbContext>().UseSqlite("Data Source=optiksinav.db").Options);
}

public sealed class SqlServerDesignTimeFactory : IDesignTimeDbContextFactory<SqlServerDbContext>
{
    public SqlServerDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqlServerDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=OptikSinav;Trusted_Connection=True;TrustServerCertificate=True")
            .Options);
}

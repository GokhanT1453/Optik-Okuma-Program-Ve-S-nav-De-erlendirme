using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OptikSinav.BLL.Freeform;
using OptikSinav.BLL.Templates;
using OptikSinav.BLL.WordPapers;
using OptikSinav.Entities;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

public static class BusinessSetup
{
    /// <summary>
    /// Veritabanını ve bütün servisleri kaydeder. Çağıranın ayrıca <see cref="ICurrentUser"/>, <see cref="ISecretProtector"/>,
    /// <see cref="StorageFolders"/> ve <see cref="MailOptions"/> vermesi gerekir.
    /// </summary>
    public static IServiceCollection AddOptikSinavServices(this IServiceCollection services, string databaseProvider, string connectionString)
    {
        services.AddOptikSinavDatabase(databaseProvider, connectionString);

        // Yetki, işlem kaydı ve hesaplar
        services.AddScoped<CourseAccessService>();
        services.AddScoped<AuditService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<MailHealth>();
        services.AddScoped<MailService>();
        services.AddScoped<SessionService>();
        services.AddScoped<PasswordResetService>();
        services.AddScoped<AccountService>();
        services.AddScoped<UserService>();
        services.AddScoped<InstitutionService>();
        services.AddScoped<HandoverService>();
        services.AddScoped<DashboardService>();

        // Dersler
        services.AddScoped<CourseService>();
        services.AddScoped<DepartmentService>();
        services.AddScoped<TopicService>();
        services.AddScoped<StudentListService>();

        // Sınavlar, kâğıtlar ve sonuçlar
        services.AddScoped<ExamService>();
        services.AddScoped<ExamProcessingService>();
        services.AddScoped<PaperService>();
        services.AddScoped<PaperReadingService>();
        services.AddScoped<ReportService>();
        services.AddScoped<SimilarityService>();
        services.AddScoped<StudentResultService>();
        services.AddScoped<QuestionPaperService>();
        services.AddScoped<FreeformService>();
        services.AddScoped<TemplateService>();
        services.AddScoped<WordPaperService>();

        // Dosyalar
        services.AddSingleton<ScanImageStore>();
        services.AddSingleton<BulkScanStore>();
        services.AddSingleton<QuestionPaperStore>();
        services.AddSingleton<WordPaperStore>();
        return services;
    }

    /// <summary>Hesapların saklandığı yer, hesap ve şifre kuralları.</summary>
    public static IdentityBuilder AddOptikSinavAccounts(this IdentityBuilder identity)
    {
        identity.Services.RemoveAll<IPasswordValidator<ApplicationUser>>(); // Identity'nin kendi şifre kuralları yerine PasswordPolicy
        return identity
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddUserValidator<AccountEmailValidator>() // benzersiz e-posta; öğrencide boş olabilir
            .AddPasswordValidator<PasswordPolicy>()
            .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();
    }
}

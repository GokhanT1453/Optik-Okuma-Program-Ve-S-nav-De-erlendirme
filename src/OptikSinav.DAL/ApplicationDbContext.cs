using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;

namespace OptikSinav.DAL;

/// <summary>
/// Uygulamanın veri bağlamı. Identity tablolarına ek olarak sınav değerlendirme tablolarını içerir
///. Sağlayıcıya özel migration'lar için
/// <see cref="SqliteDbContext"/> ve <see cref="SqlServerDbContext"/> bu sınıftan türetilir.
/// </summary>
public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    protected ApplicationDbContext(DbContextOptions options) : base(options) { }

    public DbSet<Institution> Institutions => Set<Institution>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<CourseTopic> CourseTopics => Set<CourseTopic>();
    public DbSet<CourseAssignment> CourseAssignments => Set<CourseAssignment>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<CourseStudent> CourseStudents => Set<CourseStudent>();
    public DbSet<Exam> Exams => Set<Exam>();
    public DbSet<ExamQuestion> ExamQuestions => Set<ExamQuestion>();
    public DbSet<ExamQuestionTopic> ExamQuestionTopics => Set<ExamQuestionTopic>();
    public DbSet<AnswerKey> AnswerKeys => Set<AnswerKey>();
    public DbSet<StudentExamPaper> StudentExamPapers => Set<StudentExamPaper>();
    public DbSet<StudentAnswer> StudentAnswers => Set<StudentAnswer>();
    public DbSet<ExamResult> ExamResults => Set<ExamResult>();
    public DbSet<ScanRecord> ScanRecords => Set<ScanRecord>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<FormTemplate> FormTemplates => Set<FormTemplate>();
    public DbSet<WordPaper> WordPapers => Set<WordPaper>();
    public DbSet<UsedPassword> PasswordHistory => Set<UsedPassword>();
    public DbSet<PasswordResetRequest> PasswordResetRequests => Set<PasswordResetRequest>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<MailSettings> MailSettings => Set<MailSettings>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Identity tablolarının şeması için base çağrısı zorunludur.
        base.OnModelCreating(builder);

        // Kurumu olan hiçbir kayıt kurum silinerek ortada kalmaz.
        builder.Entity<Institution>(e => e.HasIndex(i => i.Name).IsUnique());

        builder.Entity<Department>(e => e.HasIndex(d => new { d.University, d.Name }).IsUnique());

        builder.Entity<Course>(e =>
        {
            // Aynı bölümde, aynı dönemde aynı ders kodu bir kez. Bölümü boş dersler için denetim CoursesController'dadır
            // (veritabanları boş değerleri birbirinden farklı sayar).
            e.HasIndex(c => new { c.Code, c.Term, c.DepartmentId }).IsUnique();
            e.HasOne(c => c.Department).WithMany(d => d.Courses).HasForeignKey(c => c.DepartmentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(c => c.Institution).WithMany().HasForeignKey(c => c.InstitutionId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CourseTopic>(e =>
        {
            e.HasIndex(t => new { t.CourseId, t.SortOrder });
            e.HasOne(t => t.Course).WithMany(c => c.Topics).HasForeignKey(t => t.CourseId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExamQuestionTopic>(e =>
        {
            e.HasIndex(q => new { q.ExamId, q.QuestionNumber }).IsUnique(); // Bir soru en fazla bir konuda
            e.HasOne(q => q.Exam).WithMany(x => x.QuestionTopics).HasForeignKey(q => q.ExamId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(q => q.Topic).WithMany(t => t.Questions).HasForeignKey(q => q.TopicId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CourseAssignment>(e =>
        {
            e.HasIndex(a => new { a.CourseId, a.UserId }).IsUnique();
            e.HasOne(a => a.Course).WithMany(c => c.Assignments).HasForeignKey(a => a.CourseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(a => a.User).WithMany(u => u.CourseAssignments).HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Student>(e =>
        {
            e.HasIndex(s => new { s.InstitutionId, s.StudentNumber }).IsUnique();
            e.HasOne(s => s.Institution).WithMany().HasForeignKey(s => s.InstitutionId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CourseStudent>(e =>
        {
            e.HasIndex(s => new { s.CourseId, s.StudentId, s.OwnerId }).IsUnique(); // her öğretim elemanının listesinde bir kez
            e.HasOne(s => s.Course).WithMany(c => c.Students).HasForeignKey(s => s.CourseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.Student).WithMany(s => s.Courses).HasForeignKey(s => s.StudentId).OnDelete(DeleteBehavior.Cascade);
        });

        // Bir öğrencinin en çok bir hesabı olur; hesabı olan öğrenci kaydı silinemez.
        builder.Entity<ApplicationUser>(e =>
        {
            e.HasOne(u => u.Student).WithOne(s => s.Account).HasForeignKey<ApplicationUser>(u => u.StudentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(u => u.Institution).WithMany().HasForeignKey(u => u.InstitutionId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(u => u.RequestedInstitutionId);
        });

        builder.Entity<UsedPassword>(e =>
        {
            e.HasIndex(p => p.UserId);
            e.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PasswordResetRequest>(e =>
        {
            e.HasIndex(r => r.TokenHash);
            e.HasIndex(r => new { r.IpAddress, r.CreatedAt });
            e.HasIndex(r => new { r.UserId, r.CreatedAt });
            e.HasOne(r => r.User).WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserSession>(e =>
        {
            e.HasIndex(s => s.UserId);
            e.HasIndex(s => s.LastActivityAt);
            e.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<MailSettings>(e => e.Property(m => m.Id).ValueGeneratedNever());

        builder.Entity<Exam>(e =>
        {
            // Sınavı olan ders yanlışlıkla silinip sonuçlar kaybolmasın.
            e.HasOne(x => x.Course).WithMany(c => c.Exams).HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.Status);
            e.Property(x => x.BookletCount).HasDefaultValue(1);
            // Sınavda kullanılan şablon silinemez (pasife alınabilir).
            e.HasOne(x => x.FormTemplate).WithMany(t => t.Exams).HasForeignKey(x => x.FormTemplateId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<FormTemplate>(e =>
        {
            e.HasIndex(t => t.Name);
            e.HasOne(t => t.Institution).WithMany().HasForeignKey(t => t.InstitutionId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<WordPaper>(e =>
        {
            e.HasKey(p => p.ExamId);
            e.Property(p => p.ExamId).ValueGeneratedNever();
            e.HasOne(p => p.Exam).WithOne().HasForeignKey<WordPaper>(p => p.ExamId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExamQuestion>(e =>
        {
            e.HasIndex(q => new { q.ExamId, q.Booklet, q.Number }).IsUnique();
            e.Property(q => q.Booklet).HasDefaultValue(Entities.Booklets.First); // eski kayıtlar tek kitapçıklıdır
            e.HasOne(q => q.Exam).WithMany(x => x.Questions).HasForeignKey(q => q.ExamId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<AnswerKey>(e =>
        {
            e.HasIndex(k => new { k.ExamId, k.Version }).IsUnique();
            e.Property(k => k.Booklet).HasDefaultValue(Entities.Booklets.First);
            e.HasOne(k => k.Exam).WithMany(x => x.AnswerKeys).HasForeignKey(k => k.ExamId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StudentExamPaper>(e =>
        {
            e.HasOne(p => p.Exam).WithMany(x => x.Papers).HasForeignKey(p => p.ExamId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Student).WithMany(s => s.Papers).HasForeignKey(p => p.StudentId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(p => new { p.ExamId, p.Status });
            e.HasIndex(p => new { p.ExamId, p.ReadStudentNumber });
        });

        builder.Entity<StudentAnswer>(e =>
        {
            e.HasIndex(a => new { a.PaperId, a.QuestionNumber }).IsUnique();
            e.HasOne(a => a.Paper).WithMany(p => p.Answers).HasForeignKey(a => a.PaperId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExamResult>(e =>
        {
            e.HasIndex(r => r.PaperId).IsUnique();
            e.HasIndex(r => r.ExamId);
            e.HasOne(r => r.Paper).WithOne(p => p.Result).HasForeignKey<ExamResult>(r => r.PaperId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ScanRecord>(e => e.HasIndex(s => s.ExamId));
        builder.Entity<AuditLog>(e =>
        {
            e.HasIndex(a => a.CreatedAt);
            e.HasIndex(a => a.InstitutionId);
        });
    }

    /// <summary>Sınavın yapıldığı kurumun öğrencileri. Öğrenci numarası yalnızca kurum içinde tek olduğu için kâğıttaki numara bunlarda aranır.</summary>
    public IQueryable<Student> StudentsOf(Exam exam)
    {
        var courseId = exam.CourseId;
        return Students.Where(s => Courses.Any(c => c.Id == courseId && c.InstitutionId == s.InstitutionId));
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // İyimser eşzamanlılık: sınav her güncellendiğinde sürüm damgası yenilenir.
        // Aynı sınav iki cihazdan aynı anda değiştirilirse ikinci kayıt DbUpdateConcurrencyException alır.
        foreach (var entry in ChangeTracker.Entries<Exam>().Where(e => e.State == EntityState.Modified))
            entry.Entity.Version = Guid.NewGuid();

        await KeepPasswordHistoryAsync(cancellationToken);
        return await base.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Şifre özeti değişen her hesabın yeni özeti geçmişe eklenir, son üçünden eskisi silinir. Burada yapılır, çünkü şifre
    /// birçok yoldan değişir (kendisi, yönetici, öğretim elemanı, e-posta bağlantısı) ve hiçbiri atlanmamalıdır.
    /// </summary>
    private async Task KeepPasswordHistoryAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in ChangeTracker.Entries<ApplicationUser>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
        {
            if (entry.Entity.PasswordHash is not { } hash) continue;
            if (entry.State == EntityState.Modified)
            {
                if (entry.Property(u => u.PasswordHash).OriginalValue == hash) continue;
                PasswordHistory.RemoveRange(await PasswordHistory.Where(p => p.UserId == entry.Entity.Id)
                    .OrderByDescending(p => p.Id).Skip(UsedPassword.Kept - 1).ToListAsync(cancellationToken));
            }
            PasswordHistory.Add(new UsedPassword { UserId = entry.Entity.Id, PasswordHash = hash });
        }
    }
}

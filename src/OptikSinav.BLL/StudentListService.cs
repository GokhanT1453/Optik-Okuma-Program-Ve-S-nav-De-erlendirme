using System.Security.Claims;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.BLL.Analysis;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Listeye eklemenin sonucu.</summary>
/// <param name="Updated">Adı veya şubesi değişen öğrenci sayısı.</param>
/// <param name="Same">Listede aynı bilgilerle zaten bulunanlar.</param>
/// <param name="Notes">Alınmayan satırlar ve değiştirilmeyen adlar.</param>
public sealed record StudentImport(int Added, int Updated, int Same, IReadOnlyList<string> Notes)
{
    public string Summary => Added + Updated + Same == 0 ? "Listeye alınabilecek öğrenci bulunamadı."
        : string.Join(", ", new[]
        {
            Added > 0 ? $"{Added} öğrenci eklendi" : null,
            Updated > 0 ? $"{Updated} öğrencinin bilgisi güncellendi" : null,
            Same > 0 ? $"{Same} öğrenci zaten listedeydi" : null
        }.Where(p => p is not null)) + ".";
}

/// <summary>Açılan hesabın kullanıcı adı ve şifresi. Şifre yalnızca o an gösterilir, hiçbir yerde saklanmaz.</summary>
public sealed record FirstPassword(string UserName, string FullName, string? Section, string Password);

/// <summary>
/// Öğretim elemanının dersteki öğrenci listesi ve öğrencilerin giriş hesapları. Öğrenci kaydı (numara, ad) kurumda ortaktır;
/// bir öğretim elemanı, başkasının listesinde de bulunan bir öğrencinin adını değiştiremez.
/// </summary>
public class StudentListService(
    ApplicationDbContext db,
    CourseAccessService access,
    UserManager<ApplicationUser> users,
    SessionService sessions,
    AuditService audit)
{
    /// <summary>Kullanıcının dersteki öğrencileri, şubeye ve numaraya göre.</summary>
    public Task<List<CourseStudent>> ListAsync(ClaimsPrincipal user, int courseId) =>
        access.CourseStudents(user).AsNoTracking().Include(s => s.Student.Account).Where(s => s.CourseId == courseId)
            .OrderBy(s => s.Section == null).ThenBy(s => s.Section).ThenBy(s => s.Student.StudentNumber).ToListAsync();

    /// <summary>Listedeki bir satır; öğrencisi, hesabı ve dersiyle.</summary>
    public Task<CourseStudent?> FindAsync(ClaimsPrincipal user, int rowId) =>
        access.CourseStudents(user).Include(s => s.Student.Account).Include(s => s.Course).FirstOrDefaultAsync(s => s.Id == rowId);

    /// <summary>Doldurulacak boş liste (.xlsx). Numara sütunu metindir: Excel baştaki sıfırları silmez, uzun numarayı kısaltmaz.</summary>
    public static byte[] SampleFile()
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Öğrenciler");
        string[] heads = ["Öğrenci No", "Ad Soyad", "Şube"];
        for (var i = 0; i < heads.Length; i++) sheet.Cell(1, i + 1).Value = heads[i];
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Column(1).Style.NumberFormat.Format = "@";
        sheet.Column(1).Width = 18;
        sheet.Column(2).Width = 34;
        sheet.Column(3).Width = 10;
        sheet.SheetView.FreezeRows(1);
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>Dosyadaki öğrenciler. Şubeler ayrı sayfalardaysa bütün sayfalar okunur.</summary>
    /// <returns>Numara ve ad sütunu bulunamadıysa null.</returns>
    /// <exception cref="InvalidOperationException">Dosya okunamadığında.</exception>
    public static StudentList? ReadFile(UploadedFile file)
    {
        var sheets = ListFileReader.Read(file, StudentListParser.SplitText)
            .Select(s => (s.Name, List: StudentListParser.Parse(s.Rows))).Where(s => s.List is not null).ToList();
        if (sheets.Count == 0) return null;
        if (sheets.Count == 1) return sheets[0].List;
        return new StudentList(
            sheets.SelectMany(s => s.List!.Students).ToList(),
            sheets.SelectMany(s => s.List!.Skipped.Select(k => k with { Reason = $"\"{s.Name}\" sayfası: {k.Reason}" })).ToList());
    }

    public async Task<StudentImport> AddAsync(int courseId, StudentList list, ClaimsPrincipal user)
    {
        var numbers = list.Students.Select(s => s.Number).Distinct().ToList();
        var institutionId = await db.Courses.Where(c => c.Id == courseId).Select(c => c.InstitutionId).FirstAsync();
        var ownerId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var known = new Dictionary<string, Student>();
        foreach (var part in numbers.Chunk(500)) // SQLite ve SQL Server'ın parametre sınırı
            foreach (var s in await db.Students.Include(s => s.Account).Where(s => s.InstitutionId == institutionId && part.Contains(s.StudentNumber)).ToListAsync())
                known[s.StudentNumber] = s;
        var rows = (await access.CourseStudents(user).Where(c => c.CourseId == courseId).ToListAsync())
            .GroupBy(c => c.StudentId).ToDictionary(g => g.Key, g => g.OrderBy(c => c.OwnerId is null).First());
        var foreign = await OthersStudentsAsync(user);

        int added = 0, same = 0;
        var updated = new HashSet<string>();
        var fresh = new Dictionary<string, CourseStudent>();
        var notes = list.Skipped.Select(s => $"{s.Row}. satır: {s.Reason}").ToList();
        foreach (var line in list.Students)
        {
            if (!known.TryGetValue(line.Number, out var student))
                db.Students.Add(known[line.Number] = student = new Student { StudentNumber = line.Number, FullName = line.FullName, InstitutionId = institutionId });

            var renamed = student.FullName != line.FullName;
            if (renamed && foreign.Contains(student.Id))
            {
                renamed = false;
                if (!ExamNaming.SameName(student.FullName, line.FullName))
                    notes.Add($"{line.Number}: sistemde {student.FullName} adıyla kayıtlı ve başka bir öğretim elemanının listesinde de var; adı {line.FullName} olarak değiştirilmedi");
            }
            if (renamed) Rename(student, line.FullName);

            var row = fresh.GetValueOrDefault(line.Number) ?? rows.GetValueOrDefault(student.Id);
            if (row is null)
            {
                db.CourseStudents.Add(fresh[line.Number] = new CourseStudent { CourseId = courseId, OwnerId = ownerId, Student = student, Section = line.Section });
                added++;
                continue;
            }
            // Dosyada şube yazmıyorsa kayıtlı şube korunur.
            var moved = line.Section is not null && line.Section != row.Section;
            if (moved) row.Section = line.Section;
            if (fresh.ContainsKey(line.Number)) continue;
            if (renamed || moved) updated.Add(line.Number);
            else same++;
        }

        if (added + updated.Count > 0)
            audit.Add("OgrencilerEklendi", nameof(Course), courseId, $"{added} eklendi, {updated.Count} güncellendi: {string.Join(", ", list.Students.Select(s => s.Number))}");
        await db.SaveChangesAsync();
        return new StudentImport(added, updated.Count, same, notes);
    }

    /// <summary>Adın değişmesine izin yoksa yalnızca şube kaydedilir ve uyarı döner.</summary>
    public async Task<OperationResult> UpdateAsync(CourseStudent row, string fullName, string? section, ClaimsPrincipal user)
    {
        var changes = new List<string>();
        if (row.Section != section) changes.Add($"şube: {row.Section ?? "-"} → {section ?? "-"}");
        row.Section = section;

        var refused = false;
        if (row.Student.FullName != fullName)
        {
            refused = (await OthersStudentsAsync(user)).Contains(row.StudentId);
            if (!refused)
            {
                changes.Add($"ad: {row.Student.FullName} → {fullName}");
                Rename(row.Student, fullName);
            }
        }
        if (changes.Count > 0) audit.Add("OgrenciGuncellendi", nameof(Student), row.StudentId, $"{row.Student.StudentNumber}, {string.Join(", ", changes)}");
        await db.SaveChangesAsync();
        return refused
            ? OperationResult.Warn("Bu öğrenci başka bir öğretim elemanının listesinde de var; adını yalnızca yönetici, Kullanıcılar sayfasından değiştirebilir. Şube kaydedildi.")
            : OperationResult.Ok(changes.Count == 0 ? "Değiştirilen bir bilgi yok." : "Öğrenci bilgileri kaydedildi.");
    }

    /// <summary>Listeden çıkarır. Sınav sonuçları kalır; hiçbir yerde kullanılmayan öğrenci kaydı da silinir.</summary>
    public async Task RemoveAsync(int courseId, IReadOnlyList<CourseStudent> rows)
    {
        db.CourseStudents.RemoveRange(rows);
        audit.Add("OgrencilerListedenCikarildi", nameof(Course), courseId, string.Join(", ", rows.Select(r => r.Student.StudentNumber)));
        await db.SaveChangesAsync();

        foreach (var part in rows.Select(r => r.StudentId).Chunk(500))
            await db.Students.Where(s => part.Contains(s.Id) && s.Papers.Count == 0 && s.Courses.Count == 0 && s.Account == null).ExecuteDeleteAsync();
    }

    /// <summary>Kullanıcının dersteki bütün listesini boşaltır; başka öğretim elemanının listesine dokunmaz.</summary>
    public async Task ClearAsync(ClaimsPrincipal user, int courseId)
    {
        var rows = await access.CourseStudents(user).Include(s => s.Student).Where(s => s.CourseId == courseId).ToListAsync();
        if (rows.Count > 0) await RemoveAsync(courseId, rows);
    }

    // ------------------------------------------------------------------ Giriş hesapları

    /// <summary>
    /// Hesabı olmayan öğrencilere hesap açar: kullanıcı adı öğrenci numarası, rol Öğrenci. Verilen ilk şifreyi öğrenci
    /// girişte değiştirmek zorundadır. Aynı numara başka bir kurumun öğrencisindeyse kullanıcı adına kurumun sıra numarası
    /// eklenir ("2026100-3"); kullanıcı adı bütün kurumlarda tektir.
    /// </summary>
    /// <param name="rowId">Yalnızca bu öğrenciye; null ise listedeki herkese.</param>
    public async Task<(IReadOnlyList<FirstPassword> Opened, IReadOnlyList<string> Problems)> OpenAccountsAsync(ClaimsPrincipal user, int courseId, int? rowId)
    {
        var rows = await access.CourseStudents(user).Include(s => s.Student.Account)
            .Where(s => s.CourseId == courseId && s.Student.Account == null && (rowId == null || s.Id == rowId))
            .OrderBy(s => s.Section).ThenBy(s => s.Student.StudentNumber).ToListAsync();
        var opened = new List<FirstPassword>();
        var problems = new List<string>();
        foreach (var row in rows.Where(r => r.Student.Account is null)) // aynı öğrenci iki satırda olabilir
        {
            var student = row.Student;
            var account = new ApplicationUser
            {
                UserName = student.StudentNumber, FullName = student.FullName, StudentId = student.Id, InstitutionId = student.InstitutionId, HasFirstPassword = true
            };
            if (await users.FindByNameAsync(account.UserName) is { } taken && taken.InstitutionId != student.InstitutionId)
                account.UserName = $"{student.StudentNumber}-{student.InstitutionId}";
            var password = TemporaryPassword.New(PasswordPolicy.OwnerOf(account));
            var result = await users.CreateAsync(account, password);
            if (!result.Succeeded)
            {
                problems.Add($"{student.StudentNumber} {student.FullName}: {string.Join(" ", result.Errors.Select(IdentityErrors.Translate))}");
                continue;
            }
            await users.AddToRoleAsync(account, AppRoles.Ogrenci);
            opened.Add(new FirstPassword(account.UserName, student.FullName, row.Section, password));
        }
        if (opened.Count > 0)
        {
            audit.Add("OgrenciHesaplariAcildi", nameof(Course), courseId, string.Join(", ", opened.Select(o => o.UserName)));
            await db.SaveChangesAsync();
        }
        return (opened, problems);
    }

    /// <summary>
    /// İlk şifresini kaybeden öğrenciye yenisini verir. Kendi şifresini belirlemiş öğrencininkini yalnızca yönetici
    /// değiştirebilir (Kullanıcılar sayfası): öğretim elemanı onun hesabına girip başka derslerdeki sonuçlarını göremesin.
    /// </summary>
    /// <returns>Yenilenemiyorsa null.</returns>
    public async Task<FirstPassword?> RenewPasswordAsync(CourseStudent row)
    {
        if (row.Student.Account is not { HasFirstPassword: true } account) return null;
        var password = TemporaryPassword.New(PasswordPolicy.OwnerOf(account));
        var result = await users.ResetPasswordAsync(account, await users.GeneratePasswordResetTokenAsync(account), password);
        if (!result.Succeeded) return null;
        await users.SetLockoutEndDateAsync(account, null);
        await users.ResetAccessFailedCountAsync(account);
        audit.Add("OgrenciSifresiYenilendi", nameof(ApplicationUser), account.Id, account.UserName);
        await db.SaveChangesAsync();
        await sessions.EndAllAsync(account.Id, SessionEnd.SifreDegisti);
        return new FirstPassword(account.UserName!, row.Student.FullName, row.Section, password);
    }

    /// <summary>Hesabın adı da değişir; öğrenci kendi adını değiştiremez.</summary>
    private static void Rename(Student student, string fullName)
    {
        student.FullName = fullName;
        if (student.Account is { } account) account.FullName = fullName;
    }

    /// <summary>Başka öğretim elemanlarının listelerinde de bulunan öğrenciler.</summary>
    private Task<HashSet<int>> OthersStudentsAsync(ClaimsPrincipal user)
    {
        var own = access.CourseStudents(user);
        return db.CourseStudents.Where(c => !own.Any(o => o.Id == c.Id)).Select(c => c.StudentId).ToHashSetAsync();
    }
}

using Microsoft.EntityFrameworkCore;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.DAL;

namespace OptikSinav.BLL;

/// <summary>Arama kutusunda bir başlık altında toplanan adlar.</summary>
public sealed record ChoiceGroup(string Label, IReadOnlyList<string> Names);

/// <summary>Arama kutusunun içeriği (Views/Shared/_ChoiceOptions).</summary>
public sealed record ChoiceList(string? Selected, IReadOnlyList<ChoiceGroup> Groups);

/// <summary>Ders formundaki bölüm seçimi. Listede olmayan bir ad seçildiyse ilk kayıtta oluşturulur.</summary>
public class DepartmentService(ApplicationDbContext db)
{
    /// <summary>Önce kurumun derslerinde kullanılan bölümler, sonra hazır liste.</summary>
    public async Task<List<ChoiceGroup>> OptionsAsync(int? institutionId)
    {
        // Dersi kalmayan bölüm önerilmez; yanlış yazılmış bir ad düzeltilince listeden kendiliğinden düşer.
        var used = await db.Departments.Where(d => d.Courses.Any(c => c.InstitutionId == institutionId))
            .Select(d => d.Name).Distinct().OrderBy(n => n).ToListAsync();
        return [new("Kurumunuzda kullanılanlar", used), new("Tüm bölümler ve programlar", AcademicCatalog.Departments)];
    }

    /// <summary>Bölümü bulur, yoksa bağlama ekler (kaydı çağıran yapar).</summary>
    public async Task<Department> FindOrCreateAsync(string university, string name)
    {
        // Karşılaştırma Türkçe harf kuralıyla yapılır; veritabanı "İ/i, I/ı" eşleşmesini bilmediği için bellekte.
        var all = await db.Departments.ToListAsync();
        var found = all.FirstOrDefault(d => ExamNaming.SameName(d.University, university) && ExamNaming.SameName(d.Name, name));
        if (found is not null) return found;

        var created = new Department { University = ExamNaming.Clean(university), Name = ExamNaming.Clean(name) };
        db.Departments.Add(created);
        return created;
    }
}

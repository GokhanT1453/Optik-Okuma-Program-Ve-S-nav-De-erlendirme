using OptikSinav.Entities;
using OptikSinav.Helpers;

namespace OptikSinav.Tests;

public class ExamNamingTests
{
    [Theory]
    [InlineData("Manisa Celal Bayar Üniversitesi", "Bilgisayar Programcılığı", "Matematik", ExamType.AraSinav, null, null,
        "Manisa Celal Bayar Üniversitesi, Bilgisayar Programcılığı Bölümü, Matematik Dersi Vize Sınavı")]
    [InlineData("Ege Üniversitesi", "Fizik Bölümü", "Fizik Dersi", ExamType.Final, null, null,
        "Ege Üniversitesi, Fizik Bölümü, Fizik Dersi Final Sınavı")]
    [InlineData(null, null, "Matematik", ExamType.AraSinav, 2, " 1.  Öğretim ", "Matematik Dersi 2. Vize Sınavı (1. Öğretim)")]
    [InlineData("  ", "", "TARİH", ExamType.Butunleme, null, "", "TARİH Dersi Bütünleme Sınavı")]
    [InlineData("Ege Üniversitesi", "Tıp FAKÜLTESİ", "Anatomi", ExamType.Diger, null, null, "Ege Üniversitesi, Tıp FAKÜLTESİ, Anatomi Dersi Sınavı")]
    public void Title_is_composed_from_selections(string? university, string? department, string course, ExamType type, int? sequence, string? note, string expected) =>
        Assert.Equal(expected, ExamNaming.Compose(university, department, course, type, sequence, note));

    [Fact]
    public void Title_never_exceeds_column_length() =>
        Assert.Equal(ExamNaming.MaxLength, ExamNaming.Compose(new string('Ü', 150), new string('B', 150), new string('D', 150), ExamType.Final).Length);

    [Theory]
    [InlineData("İSTANBUL ÜNİVERSİTESİ", "istanbul üniversitesi", true)]
    [InlineData("Iğdır  Üniversitesi", " ığdır üniversitesi", true)]
    [InlineData("Ege Üniversitesi", "Gediz Üniversitesi", false)]
    public void Names_are_matched_with_turkish_letters(string a, string b, bool same) => Assert.Equal(same, ExamNaming.SameName(a, b));

    [Fact]
    public void Catalog_has_no_duplicates()
    {
        Assert.Contains("Manisa Celal Bayar Üniversitesi", AcademicCatalog.Universities);
        Assert.Contains("Bilgisayar Programcılığı", AcademicCatalog.Departments);
        Assert.Equal(AcademicCatalog.Universities.Count, AcademicCatalog.Universities.Distinct().Count());
        Assert.Equal(AcademicCatalog.Departments.Count, AcademicCatalog.Departments.Distinct().Count());
    }
}

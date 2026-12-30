using OptikSinav.Entities;
namespace OptikSinav.BLL.Scoring;

/// <summary>
/// OCR ile okunan öğrenci kimlik alanlarının (numara, ad-soyad) kullanılabilir olup olmadığını denetler.
/// El yazısı okunamadığında OCR motoru alanı boş bırakır veya okunamayan karakterleri '?' ile işaretler;
/// bu durumda kâğıt kontrol kuyruğuna alınır ve kullanıcıdan eksik bilgiyi girmesi istenir.
/// </summary>
public static class StudentIdentityCheck
{
    public static bool IsNumberReadable(string? studentNumber) =>
        !string.IsNullOrWhiteSpace(studentNumber) && studentNumber.Trim().All(char.IsDigit);

    public static bool IsNameReadable(string? studentName) =>
        !string.IsNullOrWhiteSpace(studentName) && !studentName.Contains('?');

    public static IReadOnlyList<string> FindProblems(string? studentNumber, string? studentName)
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(studentNumber) || studentNumber.Contains('?'))
            problems.Add("Öğrenci numarası okunamadı");
        else if (!studentNumber.Trim().All(char.IsDigit))
            problems.Add("Öğrenci numarası yalnızca rakamlardan oluşmalı");

        if (string.IsNullOrWhiteSpace(studentName) || studentName.Contains('?'))
            problems.Add("Ad-soyad okunamadı");

        return problems;
    }
}

using System.Globalization;
using System.Text;

namespace OptikSinav.Helpers;

/// <summary>Şifrenin sahibi: adı, kullanıcı adı ve doğum yılı şifrede geçemez.</summary>
/// <param name="BirthYear">Kişi yazmadıysa null; o zaman yalnızca diğerleri denetlenir.</param>
public sealed record PasswordOwner(string FullName, string? UserName, int? BirthYear);

/// <summary>Şifre kuralları. Kullanıcının seçtiği ve sistemin ürettiği bütün şifreler bunlara uyar; son üç şifre ayrıca denetlenir.</summary>
public static class PasswordRules
{
    public const int MinLength = 6, MaxLength = 100;

    /// <summary>Şifre kutularının altındaki açıklama.</summary>
    public const string Hint = "En az 6 karakter; büyük harf, küçük harf, rakam ve özel karakter (! ? * gibi) içermeli. Adınız, soyadınız, kullanıcı adınız, doğum yılınız ve 123 ya da 987 gibi ardışık rakamlar geçemez.";

    /// <summary>Daha kısa ad ("Er") rastgele yazılmış şifrede de bulunabilir; engellenirse kullanıcı nedenini anlamaz.</summary>
    private const int MinNameLength = 3;

    /// <returns>Uyulmayan her kural için bir ileti; şifre uygunsa boş.</returns>
    public static IReadOnlyList<string> Problems(string password, PasswordOwner owner)
    {
        var problems = new List<string>();
        void Check(bool ok, string message) { if (!ok) problems.Add(message); }

        Check(password.Length >= MinLength, $"Şifre en az {MinLength} karakter olmalıdır.");
        Check(password.Length <= MaxLength, $"Şifre en fazla {MaxLength} karakter olabilir.");
        Check(password.Any(char.IsUpper), "Şifre en az bir büyük harf içermelidir.");
        Check(password.Any(char.IsLower), "Şifre en az bir küçük harf içermelidir.");
        Check(password.Any(char.IsAsciiDigit), "Şifre en az bir rakam içermelidir.");
        Check(password.Any(c => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c)), "Şifre en az bir özel karakter (! ? * gibi) içermelidir.");
        Check(!HasSequence(password), "Şifrede 123 veya 987 gibi ardışık üç rakam olamaz.");

        var plain = Plain(password);
        bool Contains(string? word) => word is not null && Plain(word) is { Length: >= MinNameLength } w && plain.Contains(w, StringComparison.Ordinal);
        Check(!owner.FullName.Split([' ', '-', '\''], StringSplitOptions.RemoveEmptyEntries).Any(Contains), "Şifrede adınız veya soyadınız geçemez.");
        Check(!Contains(owner.UserName), "Şifrede kullanıcı adınız geçemez.");
        Check(!Contains(owner.BirthYear?.ToString(CultureInfo.InvariantCulture)), "Şifrede doğum yılınız geçemez.");
        return problems;
    }

    /// <summary>Artan veya azalan üç rakam: 123, 4567, 987.</summary>
    private static bool HasSequence(string password)
    {
        for (var i = 2; i < password.Length; i++)
        {
            char a = password[i - 2], b = password[i - 1], c = password[i];
            if (char.IsAsciiDigit(a) && char.IsAsciiDigit(b) && char.IsAsciiDigit(c) && b - a == c - b && Math.Abs(b - a) == 1) return true;
        }
        return false;
    }

    /// <summary>Büyük küçük harf ve Türkçe harf farkı kalkar: "IŞIL", "ışıl" ve "isil" aynı sayılır.</summary>
    private static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD)) // "ş" harf ve çengel olarak ikiye ayrılır
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c == 'ı' ? 'i' : char.ToLowerInvariant(c));
        return plain.ToString();
    }
}

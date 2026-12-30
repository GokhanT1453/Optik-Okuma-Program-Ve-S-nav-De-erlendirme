using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OptikSinav.Omr;

/// <summary>
/// Cihazdaki OCR motorunun (ML Kit / Vision / Windows OCR) ham çıktısını temizler ve OMR sonucuyla birleştirir.
/// El yazısı OCR'ı güvenilmez olabileceği için kural basittir: emin olunamayan sonuç <c>null</c> döner;
/// boş alan sunucuda kâğıdı kontrol kuyruğuna gönderir ve kullanıcıdan girmesi istenir. Tahmin yapılmaz.
/// </summary>
public static class OcrPostProcessor
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>Ad alanının basılı başlığı; el yazısıyla birlikte okunur ama adın parçası değildir.</summary>
    private static readonly HashSet<string> Labels = ["AD", "ADI", "SOYAD", "SOYADI", "ADSOYAD", "ADISOYADI", "ISIM", "OGRENCI", "OGRENCININ", "VE"];

    /// <summary>Ad-soyad: yalnızca harf ve boşluk, Türkçe büyük harf. Çok kısa / anlamsız sonuç → null.</summary>
    public static string? CleanName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Kutu başlığı OCR'a karışmışsa ("AD SOYAD ...") at
        var text = raw.Replace('\n', ' ').Replace('\r', ' ');
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetter(c)) sb.Append(c);
            else if (char.IsWhiteSpace(c) || c is '-' or '.') sb.Append(' ');
            // rakam ve diğer işaretler el yazısı ad-soyadda beklenmez; atılır
        }

        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 1 || char.IsUpper(w[0]))
            .SkipWhile(w => Labels.Contains(w.ToUpper(Turkish).Replace('İ', 'I').Replace('Ö', 'O').Replace('Ğ', 'G')))
            .ToList();
        if (words.Count == 0) return null;

        var name = string.Join(' ', words).ToUpper(Turkish);
        if (name.Count(char.IsLetter) < 4) return null;
        return name.Length > 100 ? name[..100] : name;
    }

    /// <summary>Elle yazılmış numara kutularının OCR çıktısından rakamları çıkarır (O→0, I/l→1 gibi tipik karışıklıklar düzeltilir).</summary>
    public static string? CleanDigits(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        // "Öğrenci No:" gibi basılı başlıkların harfleri rakam sanılmasın: rakama benzemeyen harf içeren kelime atılır
        raw = Regex.Replace(raw, @"\p{L}{2,}", m => m.Value.All(c => "OoDIliSsB".Contains(c)) ? m.Value : " ");
        var sb = new StringBuilder();
        foreach (var c in raw)
        {
            if (char.IsDigit(c)) sb.Append(c);
            else if (c is 'O' or 'o' or 'D') sb.Append('0');
            else if (c is 'I' or 'l' or 'i' or '|') sb.Append('1');
            else if (c is 'S' or 's') sb.Append('5');
            else if (c is 'B') sb.Append('8');
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>
    /// Öğrenci numarasını belirler. Önceliği OMR (işaretleme ızgarası) taşır çünkü daha güvenilirdir:
    ///  • OMR tam okuduysa → OMR
    ///  • OMR'de okunamayan haneler var ve OCR aynı uzunlukta rakam okuduysa → '?' haneleri OCR ile doldurulur
    ///  • Öğrenci ızgarayı hiç doldurmadıysa → OCR rakamları (yoksa null)
    /// </summary>
    public static string? MergeStudentNumber(string? omrNumber, string? ocrDigits)
    {
        if (omrNumber is null) return ocrDigits;
        if (!omrNumber.Contains('?')) return omrNumber;
        if (ocrDigits is null || ocrDigits.Length != omrNumber.Length) return omrNumber;

        var chars = omrNumber.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] == '?') chars[i] = ocrDigits[i];
            else if (chars[i] != ocrDigits[i]) return omrNumber; // çelişki varsa OCR'a güvenme
        }
        return new string(chars);
    }
}

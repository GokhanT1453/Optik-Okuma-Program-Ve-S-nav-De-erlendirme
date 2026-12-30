using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace OptikSinav.BLL;

/// <summary>Dosyanın bir sayfası; satırlar Excel'deki numaralarıyla sıralıdır (baştaki boş satırlar korunur).</summary>
public sealed record FileSheet(string Name, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// Konu ve öğrenci listesi dosyalarını (.xlsx, .csv, .txt) satır ve sütunlara çevirir. Anlamlandırma
/// TopicListParser ve StudentListParser'dadır.
/// </summary>
public static class ListFileReader
{
    public const long MaxBytes = 2 * 1024 * 1024;
    private const int MaxRows = 1000, MaxColumns = 40, MaxSheets = 20;

    /// <param name="split">Düz metin dosyasını satır ve sütunlara bölen yöntem.</param>
    /// <exception cref="InvalidOperationException">Dosya okunamadığında, kullanıcıya gösterilecek mesajla.</exception>
    public static IReadOnlyList<FileSheet> Read(UploadedFile file, Func<string, IReadOnlyList<IReadOnlyList<string>>> split)
    {
        if (file.Length == 0) throw new InvalidOperationException("Seçilen dosya boş.");
        if (file.Length > MaxBytes) throw new InvalidOperationException("Dosya en fazla 2 MB olabilir.");

        using var memory = new MemoryStream();
        using (var stream = file.Open()) stream.CopyTo(memory);
        memory.Position = 0;
        return Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".xlsx" => ReadExcel(memory),
            ".csv" or ".txt" => [new FileSheet("", split(Decode(memory.ToArray())))],
            ".xls" => throw new InvalidOperationException("Eski Excel biçimi (.xls) okunamıyor. Dosyayı .xlsx olarak kaydedip yeniden yükleyin veya listeyi kopyalayıp metin kutusuna yapıştırın."),
            _ => throw new InvalidOperationException("Dosya .xlsx, .csv veya .txt olmalı. Word veya PDF'teki listeyi kopyalayıp metin kutusuna yapıştırın.")
        };
    }

    private static List<FileSheet> ReadExcel(Stream stream)
    {
        try
        {
            using var book = new XLWorkbook(stream);
            var sheets = new List<FileSheet>();
            foreach (var sheet in book.Worksheets.Where(s => s.Visibility == XLWorksheetVisibility.Visible).Take(MaxSheets))
            {
                if (sheet.RangeUsed() is not { } used) continue;
                var rows = Enumerable.Repeat<IReadOnlyList<string>>([], used.FirstRow().RowNumber() - 1).ToList();
                rows.AddRange(used.Rows().Take(MaxRows).Select(r => (IReadOnlyList<string>)r.Cells(1, Math.Min(MaxColumns, used.ColumnCount())).Select(Text).ToList()));
                sheets.Add(new FileSheet(sheet.Name, rows));
            }
            return sheets;
        }
        catch (Exception ex) // ClosedXML bozuk veya parolalı dosyada farklı türde hatalar verir
        {
            throw new InvalidOperationException("Excel dosyası açılamadı. Dosyanın bozuk veya parolalı olmadığını kontrol edin.", ex);
        }
    }

    private static string Text(IXLCell cell)
    {
        // Excel, "1-10" yazılan hücreyi 1 Ekim tarihine çevirir; gün ve ay yeniden soru aralığı olarak okunur.
        if (cell.DataType == XLDataType.DateTime) return cell.GetDateTime() is var d ? $"{d.Day}-{d.Month}" : "";

        var shown = cell.GetFormattedString();
        if (cell.DataType != XLDataType.Number || cell.GetDouble() is not (>= 0 and < 1e15) || cell.GetDouble() % 1 != 0) return shown;

        // Uzun öğrenci numarası hücrede "2,02E+10" veya "20.230.001" görünebilir. Hücre biçimiyle eklenen baştaki
        // sıfırlar ("00000000" → 00230001) numaranın parçasıdır, korunur.
        var whole = cell.GetDouble().ToString("0", CultureInfo.InvariantCulture);
        return shown.All(char.IsAsciiDigit) && shown.TrimStart('0') == whole.TrimStart('0') ? shown : whole;
    }

    /// <summary>UTF-8 değilse Türkçe Windows kodlaması (1254) varsayılır; Excel'in "CSV" kaydı böyledir.</summary>
    private static string Decode(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetString(bytes);
        }
    }
}

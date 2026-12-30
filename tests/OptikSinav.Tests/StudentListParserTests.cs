using OptikSinav.BLL.Analysis;

namespace OptikSinav.Tests;

/// <summary>Öğrenci listesinin sütunlarını bulma ve satırları denetleme.</summary>
public class StudentListParserTests
{
    private static StudentList? Parse(string text) => StudentListParser.Parse(StudentListParser.SplitText(text));

    private static string[] Rows(StudentList? list) => list!.Students.Select(s => $"{s.Row}:{s.Number}|{s.FullName}|{s.Section}").ToArray();

    [Theory]
    [InlineData("Öğrenci No;Ad Soyad;Şube")]
    [InlineData("ÖĞRENCİ NUMARASI;ADI SOYADI;ŞUBESİ")]
    [InlineData("Öğr. No.;Adı-Soyadı;Grup")]
    [InlineData("numara;öğrencinin adı soyadı;sınıf/şube")]
    [InlineData("No;İsim Soyisim;Sınıfı")]
    public void Columns_are_found_by_their_usual_names(string heads)
    {
        Assert.Equal(["2:2026001|Ayşe Yılmaz|1-A", "3:2026002|Işıl Çağ|1-B"], Rows(Parse(heads + "\n2026001;Ayşe Yılmaz;1-A\n2026002;Işıl Çağ;1-B")));
    }

    [Fact]
    public void School_export_with_titles_order_numbers_and_split_names_is_read()
    {
        const string text = """
            T.C. ÖRNEK ÜNİVERSİTESİ;;;;;
            MAT101 Sınıf Listesi;;;;;
            ;;;;;
            Sıra No;Öğrenci No;Adı;Soyadı;Sınıf;Şube
            1;00230015;ALİ CAN;ŞAHİN;1;A
            2;0023-0016;ELİF;ÖZ;2;B
            Sıra No;Öğrenci No;Adı;Soyadı;Sınıf;Şube
            3;00230017;NUR;KAYA;1;
            ;;;;;
            Toplam;3;;;;
            """;
        var list = Parse(text);
        Assert.Equal(["5:00230015|ALİ CAN ŞAHİN|A", "6:00230016|ELİF ÖZ|B", "8:00230017|NUR KAYA|"], Rows(list));
        Assert.Single(list!.Skipped); // "Toplam | 3": numarası olup adı olmayan satır bildirilir
    }

    [Fact]
    public void List_without_headers_is_recognised_by_its_content()
    {
        Assert.Equal(["1:2026001|Ali Ak|A", "2:2026002|Banu Boz|B"], Rows(Parse("1\t2026001\tAli Ak\tA\n2\t2026002\tBanu Boz\tB")));
        Assert.Equal(["1:2026001|Ali Ak|", "2:2026002|Banu Boz|"], Rows(Parse("Ali Ak,2026001\nBanu Boz,2026002")));
        Assert.Equal(["1:2026001|Ali Ak|1", "2:2026002|Banu Boz|2"], Rows(Parse("2026001\tAli\tAk\t1\n2026002\tBanu\tBoz\t2")));
    }

    [Theory]
    [InlineData("No;Ad Soyad;Şube\n1;Ali Ak;A\n2;Banu Boz;A\n3;Can Cam;B")] // yalnızca sıra numarası var
    [InlineData("1;Ali Ak\n2;Banu Boz")]
    [InlineData("Ali Ak\nBanu Boz")]
    [InlineData("")]
    public void List_without_student_numbers_is_refused(string text) => Assert.Null(Parse(text));

    [Fact]
    public void Wrong_rows_are_reported_with_their_row_numbers()
    {
        var list = Parse("Öğrenci No;Ad Soyad;Şube\n2026001;Ali Ak;A\n2026001;ali ak;A\n2026001;Başka Biri;A\n;Numarasız Kişi;A\nabc12;Harfli No;A\n2026009;;A\n123456789012345678901;Uzun No;A\n2026002;Banu Boz;Çok uzun bir şube adı yazılmış");
        Assert.Equal(["2:2026001|Ali Ak|A"], Rows(list));
        Assert.Equal([4, 5, 6, 7, 8, 9], list!.Skipped.Select(s => s.Row)); // 3. satır aynı öğrencidir, sessizce geçilir
        Assert.Contains("2. satırda Ali Ak", list.Skipped[0].Reason);
        Assert.Contains("yalnızca rakam", list.Skipped[2].Reason);
    }

    [Fact]
    public void Class_year_is_not_taken_as_the_section()
    {
        Assert.Equal(["2:2026001|Ali Ak|"], Rows(Parse("Öğrenci No;Ad Soyad;Sınıf\n2026001;Ali Ak;2")));
        Assert.Equal(["2:151|Ali Ak|9-A"], Rows(Parse("No;Ad Soyad;Sınıf\n151;Ali Ak;9-A")));
    }
}

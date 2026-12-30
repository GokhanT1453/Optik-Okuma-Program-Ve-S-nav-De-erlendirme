namespace OptikSinav.Client;

// Sunucu (OptikSinav.UI /api) ile mobil istemci arasındaki veri sözleşmeleri.
// İki taraf da bu projeye referans verdiği için alan adları her zaman uyumludur.

public sealed record LoginRequest(string UserName, string Password);

public sealed record RefreshRequest(string RefreshToken);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>ASP.NET Core Identity bearer token yanıtı.</summary>
public sealed record TokenResponse(string TokenType, string AccessToken, long ExpiresIn, string RefreshToken);

/// <param name="Menu">Kullanıcının görebileceği bölümler. 0.9 öncesi sunucularda gelmez.</param>
public sealed record MeResponse(string UserName, string FullName, IReadOnlyList<string> Roles, bool CanApprove, AppMenu? Menu = null);

/// <summary>Uygulamanın menüsü: kullanıcının rolüne göre gösterilecek bölümler (yetki yine sunucuda denetlenir).</summary>
/// <param name="Courses">Öğrenci dışındaki roller; eski sunucu göndermezse gösterilir.</param>
/// <param name="OwnResults">Öğrenci: panel yerine yalnızca kendi sonuçları.</param>
public sealed record AppMenu(bool Exams, bool Reports, bool ManageExams, bool Users, bool AuditLogs, bool Courses = true, bool OwnResults = false)
{
    /// <summary>Yönetici: sınav sekmeleri yerine kullanıcılar ve dersler. 0.15 öncesi sunucuda yönetici sınavları da görür.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ManagesOnly => Users && !Exams;
}

/// <summary>Telefon uygulamasının gömülü tarayıcısını tanıtan ek (User-Agent sonuna yazılır).</summary>
public static class AppBrowser
{
    public const string UserAgentMark = "OptikSinavApp/";
}

/// <summary>Formun köşesindeki siyah karenin çerçevedeki yeri; bütün değerler kâğıdın genişliğine / yüksekliğine oranıdır.</summary>
public sealed record CameraMark(double X, double Y, double W, double H);

/// <summary>Çerçeveli kameranın bir kâğıt türü için ayarı: çerçevenin oranı, köşe işaretleri, sayfa sayısı ve kısa yönerge.</summary>
/// <param name="Pages">Çekilecek sayfa sayısı; 0 ise önceden bilinmiyor, kullanıcı "Bitir" diyene kadar sürer.</param>
/// <param name="CanTurn">Formun yönü önceden bilinmiyor: kullanıcı çerçeveyi yatay / dikey çevirebilir.</param>
public sealed record CameraFrame(double Width, double Height, int Pages, string Tip, bool CanTurn, IReadOnlyList<CameraMark> Marks);

public sealed record ExamSummary(
    int Id,
    string CourseCode,
    string CourseName,
    string Title,
    DateTime ExamDate,
    string Status,
    string StatusText,
    int? QuestionCount,
    int OptionCount,
    int PaperCount,
    int PendingReviewCount,
    string SheetType = "OptikForm",
    int? PageCount = null,
    bool BaselineReady = false,
    string? TemplateName = null,
    int BookletCount = 1,
    bool CameraPaper = false)
{
    /// <summary>Kitapçık türleri; tek türlü sınavda boş. 0.11 öncesi sunucular bilgiyi göndermez (tek tür sayılır).</summary>
    public IReadOnlyList<string> BookletLetters => BookletCount > 1 ? [.. "ABCD"[..Math.Min(BookletCount, 4)].Select(c => c.ToString())] : [];

    /// <summary>Öğretmenin kendi sınav kâğıdı (çok sayfalı, okuma sunucuda yapılır).</summary>
    public bool IsFreeform => SheetType == "SerbestKagit";

    /// <summary>Soru kâğıdı kamerayla kaydedilmiş: karekod, kopya numarası ve öğrenci listesi yoktur. 0.12 öncesi sunucular göndermez.</summary>
    public bool HasNoCode => IsFreeform && CameraPaper;

    /// <summary>Başka kurumun optik formu: kayıtlı şablona göre sunucuda okunur (tek sayfa).</summary>
    public bool IsTemplate => SheetType == "KayitliSablon";

    /// <summary>Tanımı tamamlanmamış sınav: okutma başlamaz, önce sınav sayfasından tamamlanır.</summary>
    public bool IsDraft => Status == "Taslak";

    /// <summary>Okuma cihazda değil sunucuda yapılır (serbest kâğıt veya kayıtlı şablon).</summary>
    public bool IsServerRead => IsFreeform || IsTemplate;
}

/// <summary>
/// Sunucuda okunan kâğıdın sonucu (kayıt yapılmaz): serbest sınav kâğıdı veya kayıtlı optik şablonu.
/// Şablonda ve karekodsuz kâğıtta CopyNo = 0'dır; ad / numara kırpıntısı tanımlı değilse ilgili alan boş dizedir. Booklet: okunan kitapçık türü.
/// </summary>
public sealed record FreeformReadResponse(
    string Answers,
    double Confidence,
    IReadOnlyList<string> Warnings,
    int CopyNo,
    string? StudentNumber,
    string? StudentName,
    bool FromRoster,
    string ImageIds,
    string NameImagePng,
    string NumberImagePng,
    string? Booklet = null);

/// <summary>Bir kitapçığın son okutulan cevap anahtarı.</summary>
public sealed record BookletKey(string Booklet, string Answers, bool Approved);

/// <param name="Keys">Birden çok kitapçıklı sınavda okutulmuş anahtarlar (kitapçık başına bir tane); tek türlü sınavda null.</param>
public sealed record ExamDetail(
    ExamSummary Exam,
    string? LatestKeyAnswers,
    bool LatestKeyApproved,
    IReadOnlyList<string> AllowedActions,
    CameraFrame? Camera = null,
    IReadOnlyList<BookletKey>? Keys = null);

/// <summary>Tüm iş akışı işlemlerinin sonucu. Kind: Success | Warning | Error.</summary>
public sealed record OperationResponse(string Kind, string Message, int? EntityId = null, string? Status = null);

/// <summary>İzin verilen işlem adları (ExamDetail.AllowedActions).</summary>
public static class ExamActions
{
    public const string ScanKey = "AnahtarOkut";
    public const string ApproveKey = "AnahtarOnayla";
    public const string ScanPaper = "KagitOkut";
    public const string FinishReading = "OkumayiBitir";

    /// <summary>Sitedeki toplu okutma ve anahtar düzeltme sayfaları; 0.11 öncesi sunucular göndermez.</summary>
    public const string BulkScan = "TopluOkut";
    public const string CorrectKey = "AnahtarDuzelt";

    /// <summary>Kamerayla kaydedilen soru kâğıdı: soruları denetleme ve doğru şıkları işaretleme sayfası. 0.12 öncesi sunucular göndermez.</summary>
    public const string QuestionPaper = "SoruKagidi";

    /// <summary>Serbest kâğıt: öğretmen kopyasının boş sayfalarını referans olarak okut.</summary>
    public const string ScanBlank = "BosKagitOkut";
}

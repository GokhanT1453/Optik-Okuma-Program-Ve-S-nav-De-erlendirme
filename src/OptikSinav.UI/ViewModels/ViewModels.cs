using System.ComponentModel.DataAnnotations;
using OptikSinav.Entities;
using OptikSinav.Helpers;

namespace OptikSinav.UI.ViewModels;

// Yalnızca ekranın ihtiyacı olanlar: formlar ve sayfanın parçaları. Servislerin hazırladığı bilgiler (ExamOverview, Dashboard…)
// iş katmanındadır ve görünümler onları doğrudan kullanır.

/// <summary>Kurumunu henüz seçmemiş yöneticinin ilk giriş sayfası.</summary>
public class InstitutionChoiceViewModel
{
    /// <summary>Yöneticisi onaylamasını beklediği kurum.</summary>
    public string? Requested { get; set; }

    /// <summary>Sistemde kayıtlı kurumlar; önce bunlar önerilir.</summary>
    public List<string> Registered { get; set; } = [];
}

public class HandoverViewModel
{
    public List<BLL.HandoverItem> Items { get; set; } = [];
    public List<BLL.HandoverTeacher> Teachers { get; set; } = [];
}

public class CourseFormViewModel
{
    public int? Id { get; set; }

    [Required(ErrorMessage = "Ders kodu zorunludur.")]
    [StringLength(20, ErrorMessage = "En fazla {1} karakter.")]
    [Display(Name = "Ders Kodu")]
    public string Code { get; set; } = string.Empty;

    [Required(ErrorMessage = "Ders adı zorunludur.")]
    [StringLength(150, ErrorMessage = "En fazla {1} karakter.")]
    [Display(Name = "Ders Adı")]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "Dönem zorunludur.")]
    [StringLength(30, ErrorMessage = "En fazla {1} karakter.")]
    [Display(Name = "Dönem")]
    public string Term { get; set; } = string.Empty;

    /// <summary>Üniversite formda yoktur; yöneticinin kurumundan gelir.</summary>
    [StringLength(150, ErrorMessage = "En fazla {1} karakter.")]
    [Display(Name = "Bölüm / Program")]
    public string? Department { get; set; }

    /// <summary>Yalnızca yeni derste: ders açılırken atanan öğretim elemanı. Sonraki atamalar ders sayfasından yapılır.</summary>
    [Display(Name = "Öğretim Elemanı")]
    public string? TeacherId { get; set; }

    [StringLength(500, ErrorMessage = "En fazla {1} karakter.")]
    [Display(Name = "Açıklama")]
    public string? Description { get; set; }
}


/// <summary>Dersin öğrenci listesi, elle ekleme formu ve yüklenen dosyanın sonucu.</summary>
public class StudentListViewModel
{
    public Course Course { get; set; } = null!;
    public StudentFormViewModel Form { get; set; } = new();
    public List<CourseStudent> Students { get; set; } = [];
    public BLL.StudentImport? Import { get; set; }
}

public class StudentFormViewModel
{
    [Required(ErrorMessage = "Öğrenci numarasını yazın.")]
    [StringLength(30, ErrorMessage = "Öğrenci numarası çok uzun.")]
    [Display(Name = "Öğrenci No")]
    public string Number { get; set; } = string.Empty;

    [Required(ErrorMessage = "Ad soyad yazın.")]
    [StringLength(100, ErrorMessage = "Ad soyad en fazla {1} karakter olabilir.")]
    [Display(Name = "Ad Soyad")]
    public string FullName { get; set; } = string.Empty;

    [StringLength(CourseStudent.MaxSectionLength, ErrorMessage = "Şube en fazla {1} karakter olabilir.")]
    [Display(Name = "Şube")]
    public string? Section { get; set; }
}

/// <summary>Açılan hesapların bir kez gösterilen ilk şifreleri.</summary>
public class PasswordListViewModel
{
    public Course Course { get; set; } = null!;
    public IReadOnlyList<BLL.FirstPassword> Passwords { get; set; } = [];
    public IReadOnlyList<string> Problems { get; set; } = [];
    public bool Renewed { get; set; }
}

/// <summary>Öğrencinin kendi kesinleşmiş sonuçları.</summary>
public class MyResultsViewModel
{
    public Student? Student { get; set; }
    public List<BLL.MyResult> Results { get; set; } = [];
}

public class ExamFormViewModel
{
    public int? Id { get; set; }

    /// <summary>Kullanıcıya atanmış derslerden biri. Sınav adındaki üniversite ve bölüm bu dersten gelir.</summary>
    [Required(ErrorMessage = "Ders seçiniz.")]
    [Display(Name = "Ders")]
    public int? CourseId { get; set; }

    [Display(Name = "Sınav Türü")]
    public ExamType ExamType { get; set; }

    [Range(1, 10, ErrorMessage = "{1} ile {2} arasında olmalıdır.")]
    [Display(Name = "Kaçıncı")]
    public int? Sequence { get; set; }

    [StringLength(ExamNaming.MaxNoteLength, ErrorMessage = "En fazla {1} karakter.")]
    [Display(Name = "Ek Bilgi (isteğe bağlı)")]
    public string? TitleNote { get; set; }

    /// <summary>Yalnızca gösterim: kayıtlı ad ve seçimlerden oluşacak ad. Kaydedilen ad her zaman sunucuda oluşturulur.</summary>
    public string? CurrentTitle { get; set; }
    public string? NewTitle { get; set; }

    [Required(ErrorMessage = "Sınav tarihi zorunludur.")]
    [DataType(DataType.Date)]
    [Display(Name = "Sınav Tarihi")]
    public DateTime? ExamDate { get; set; } = DateTime.Today;

    [Range(4, 5, ErrorMessage = "Seçenek sayısı 4 veya 5 olmalıdır.")]
    [Display(Name = "Seçenek Sayısı")]
    public int OptionCount { get; set; } = 5;

    [Range(1, 1000, ErrorMessage = "Toplam puan {1} ile {2} arasında olmalıdır.")]
    [Display(Name = "Toplam Puan")]
    public double TotalPoints { get; set; } = 100;

    [Display(Name = "Puanlama Yöntemi")]
    public ScoringMethod ScoringMethod { get; set; }

    [Display(Name = "Kâğıt Türü")]
    public SheetType SheetType { get; set; }

    [Range(1, Booklets.Max, ErrorMessage = "Kitapçık türü sayısı {1} ile {2} arasında olmalıdır.")]
    [Display(Name = "Kitapçık Türü")]
    public int BookletCount { get; set; } = 1;

    /// <summary>Kâğıt türü "Kayıtlı optik şablonu" ise seçilen şablon. Seçenek sayısı şablondan gelir.</summary>
    [Display(Name = "Optik Şablonu")]
    public int? FormTemplateId { get; set; }

    /// <summary>Anahtar okutulduysa seçenek sayısı ve kâğıt türü değiştirilemez.</summary>
    public bool OptionCountLocked { get; set; }
}

public class TemplateCreateViewModel
{
    [Required(ErrorMessage = "Şablon adı zorunludur.")]
    [StringLength(120, ErrorMessage = "En fazla {1} karakter.")]
    [Display(Name = "Şablon Adı")]
    public string Name { get; set; } = string.Empty;

    [StringLength(500, ErrorMessage = "En fazla {1} karakter.")]
    [Display(Name = "Açıklama")]
    public string? Description { get; set; }
}


/// <summary>Soruları Word'den yapıştırma ekranı.</summary>
public class WordPaperViewModel
{
    public Exam Exam { get; set; } = null!;
    public bool Editable { get; set; }
    public List<BLL.WordPapers.PaperBlock> Blocks { get; set; } = [];
    public WordPaperState State { get; set; } = null!;
}

/// <summary>
/// Ekranın gösterdiği hal. Open: kâğıt henüz bitmedi (soru yok veya doğru şıkkı seçilmemiş soru var). CanPrint: PDF ve Word
/// indirilebilir. Stale: sorular kâğıt indirildikten sonra değişti. Pages ve FilledPages: ön izleme sayfalarının adresleri.
/// </summary>
public sealed record WordPaperState(Guid Version, IReadOnlyList<WordPaperQuestion> Questions, IReadOnlyList<WordPaperNote> Notes, string Summary, bool Open,
    int Columns, bool CanPrint, bool Stale, IReadOnlyList<string> Pages, IReadOnlyList<string> FilledPages);

public sealed record WordPaperQuestion(int Options, string? Answer, string Sign);

public sealed record WordPaperNote(bool Error, string Text);

/// <summary>Soru kâğıdını kamerayla kaydetme ekranı.</summary>
public class QuestionPaperViewModel
{
    public Exam Exam { get; set; } = null!;
    public bool Editable { get; set; }

    /// <summary>Sınavda yüklenmiş bir PDF var; sayfa eklenirse onun yerine geçer.</summary>
    public bool ReplacesPdf { get; set; }
    public PaperState State { get; set; } = null!;
}

/// <summary>Düzenleyicinin gösterdiği hal: sayfalar, sorular, cevaplar ve kimlik alanları.</summary>
public sealed record PaperState(IReadOnlyList<PaperStatePage> Pages, IReadOnlyList<BLL.Freeform.EditedQuestion> Questions,
    BLL.Freeform.MapArea? NameArea, BLL.Freeform.MapArea? NumberArea);

public sealed record PaperStatePage(string Url, double Width, double Height);


/// <summary>Kitapçıkların soru sırası ekranı. Texts: kitapçık → "7 12 3 …".</summary>
public class BookletOrderViewModel
{
    public Exam Exam { get; set; } = null!;
    public Dictionary<char, string> Texts { get; set; } = [];
}


public class ScanKeyViewModel
{
    public int ExamId { get; set; }

    [Required(ErrorMessage = "Cevap anahtarı okunmadı / girilmedi.")]
    [StringLength(1000)]
    [Display(Name = "Cevap Anahtarı (OMR çıktısı)")]
    public string Answers { get; set; } = string.Empty;

    /// <summary>Birden çok kitapçıklı sınavda anahtarın ait olduğu tür.</summary>
    public string? Booklet { get; set; }

    /// <summary>Görüntüden okunduysa saklanan taramanın kimliği.</summary>
    public string? ImageId { get; set; }
}

public class ScanPaperViewModel
{
    public int ExamId { get; set; }

    /// <summary>Düzeltme ekranında dolu gelir.</summary>
    public int? PaperId { get; set; }

    [StringLength(20)]
    [Display(Name = "Öğrenci No")]
    public string? StudentNumber { get; set; }

    [StringLength(100)]
    [Display(Name = "Ad Soyad")]
    public string? StudentName { get; set; }

    [Required(ErrorMessage = "Öğrenci cevapları okunmadı / girilmedi.")]
    [StringLength(1000)]
    [Display(Name = "Cevaplar (OMR çıktısı)")]
    public string Answers { get; set; } = string.Empty;

    /// <summary>Birden çok kitapçıklı sınavda öğrencinin kitapçık türü.</summary>
    public string? Booklet { get; set; }

    public string? ReviewReason { get; set; }

    /// <summary>Görüntüden okunduysa saklanan taramanın kimliği.</summary>
    public string? ImageId { get; set; }
}

public class UserFormViewModel
{
    public string? Id { get; set; }

    [Required(ErrorMessage = "Ad soyad zorunludur.")]
    [StringLength(100)]
    [Display(Name = "Ad Soyad")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Kullanıcı adı zorunludur.")]
    [StringLength(50)]
    [RegularExpression("^[a-zA-Z0-9._-]+$", ErrorMessage = "Yalnızca harf, rakam, nokta, tire ve alt çizgi.")]
    [Display(Name = "Kullanıcı Adı")]
    public string UserName { get; set; } = string.Empty;

    /// <summary>Öğrencide boş kalabilir; diğer rollerde zorunludur (denetim UserService'te).</summary>
    [EmailAddress(ErrorMessage = "Geçerli bir e-posta giriniz.")]
    [Display(Name = "E-posta")]
    public string? Email { get; set; }

    /// <summary>Yalnızca Öğrenci rolünde: hesap bu numaranın sonuçlarını görür.</summary>
    [StringLength(30, ErrorMessage = "Öğrenci numarası çok uzun.")]
    [Display(Name = "Öğrenci No")]
    public string? StudentNumber { get; set; }

    /// <summary>Hesabın, artık yeni hesaplara verilmeyen eski rolü; düzenlerken seçenek olarak kalır.</summary>
    public string? OldRole { get; set; }

    [Range(1900, 2100, ErrorMessage = "Doğum yılını dört rakamla yazın, örn. 1990.")]
    [Display(Name = "Doğum Yılı (isteğe bağlı)")]
    public int? BirthYear { get; set; }

    [Required(ErrorMessage = "Rol seçiniz.")]
    [Display(Name = "Rol")]
    public string Role { get; set; } = AppRoles.OgretimElemani;

    /// <summary>Kullanıcının atandığı dersler; yalnızca derse atanabilen rollerde dikkate alınır.</summary>
    public List<int> CourseIds { get; set; } = [];

    [Display(Name = "Aktif")]
    public bool IsActive { get; set; } = true;
}

/// <summary>Bir hesabın, yalnızca bir kez gösterilen geçici şifresi.</summary>
public class UserPasswordViewModel
{
    public BLL.FirstPassword Password { get; init; } = null!;
    public bool IsStudent { get; init; }
    public bool IsRenewed { get; init; }
}

/// <summary>Hesabım sayfası: kullanıcının kendi bilgileri ve şifresi.</summary>
public class AccountViewModel
{
    public ApplicationUser User { get; set; } = null!;
    public ProfileViewModel Profile { get; set; } = null!;
    public ChangePasswordViewModel Password { get; } = new();
    public string? Institution { get; set; }

    /// <summary>Ad ve soyadın baş harfleri; "Dr." gibi unvanlar atlanır.</summary>
    public static string Initials(string fullName) => string.Concat(fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Where(w => char.IsLetter(w[0]) && !w.EndsWith('.')).Take(2).Select(w => w[0]));
}

/// <summary>Kullanıcının kendisi hakkında değiştirebildiği bilgiler. Rol yoktur: gönderilse bile dikkate alınmaz.</summary>
public class ProfileViewModel
{
    [Required(ErrorMessage = "Ad soyad zorunludur.")]
    [StringLength(100, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [Display(Name = "Ad Soyad")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Kullanıcı adı zorunludur.")]
    [StringLength(50, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [RegularExpression("^[a-zA-Z0-9._-]+$", ErrorMessage = "Yalnızca harf (Türkçe harfler olmadan), rakam, nokta, tire ve alt çizgi.")]
    [Display(Name = "Kullanıcı Adı")]
    public string UserName { get; set; } = string.Empty;

    /// <summary>Öğrencide boş kalabilir; diğer rollerde zorunludur (denetim AccountController'da).</summary>
    [StringLength(256, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [EmailAddress(ErrorMessage = "Geçerli bir e-posta giriniz.")]
    [Display(Name = "E-posta")]
    public string? Email { get; set; }

    [Range(1900, 2100, ErrorMessage = "Doğum yılını dört rakamla yazın, örn. 1990.")]
    [Display(Name = "Doğum Yılı (isteğe bağlı)")]
    public int? BirthYear { get; set; }

    /// <summary>Yalnızca kullanıcı adı veya e-posta değişirken gerekir.</summary>
    [StringLength(128, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [DataType(DataType.Password)]
    [Display(Name = "Şimdiki Şifre")]
    public string? AccountPassword { get; set; }
}

/// <summary>Kullanıcının kendi şifresini değiştirmesi.</summary>
public class ChangePasswordViewModel
{
    [Required(ErrorMessage = "Şimdiki şifrenizi yazın.")]
    [StringLength(128, ErrorMessage = "En fazla {1} karakter girebilirsiniz.")]
    [DataType(DataType.Password)]
    [Display(Name = "Şimdiki Şifre")]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Yeni şifrenizi yazın.")]
    [StringLength(PasswordRules.MaxLength, MinimumLength = PasswordRules.MinLength, ErrorMessage = "Şifre en az {2}, en fazla {1} karakter olmalıdır.")]
    [DataType(DataType.Password)]
    [Display(Name = "Yeni Şifre")]
    public string NewPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Yeni şifrenizi bir kez daha yazın.")]
    [Compare(nameof(NewPassword), ErrorMessage = "İki yeni şifre birbirinin aynısı değil.")]
    [DataType(DataType.Password)]
    [Display(Name = "Yeni Şifre (tekrar)")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

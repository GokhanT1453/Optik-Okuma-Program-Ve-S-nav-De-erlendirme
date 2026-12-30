using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace OptikSinav.Entities;

/// <summary>
/// Sınavın iş akışı durumu. Sıra kesindir:
/// Taslak → Anahtar Bekleniyor → Anahtar Onaylandı → Okuma Devam Ediyor → Kontrol Bekliyor → Kesinleşti
/// Geçişler <see cref="Workflow.ExamWorkflow"/> tarafından sunucu tarafında denetlenir.
/// </summary>
public enum ExamStatus
{
    [Display(Name = "Taslak")] Taslak = 0,
    [Display(Name = "Anahtar Bekleniyor")] AnahtarBekleniyor = 1,
    [Display(Name = "Anahtar Onaylandı")] AnahtarOnaylandi = 2,
    [Display(Name = "Okuma Devam Ediyor")] OkumaDevamEdiyor = 3,
    [Display(Name = "Kontrol Bekliyor")] KontrolBekliyor = 4,
    [Display(Name = "Kesinleşti")] Kesinlesti = 5
}

public enum ExamType
{
    [Display(Name = "Vize (Ara Sınav)", Order = 0)] AraSinav = 0,
    [Display(Name = "Final", Order = 1)] Final = 1,
    [Display(Name = "Bütünleme", Order = 2)] Butunleme = 2,
    [Display(Name = "Kısa Sınav (Quiz)", Order = 3)] Quiz = 3,
    [Display(Name = "Mazeret Sınavı", Order = 4)] Mazeret = 5,
    [Display(Name = "Tek Ders Sınavı", Order = 5)] TekDers = 6,
    [Display(Name = "Muafiyet Sınavı", Order = 6)] Muafiyet = 7,
    [Display(Name = "Diğer", Order = 7)] Diger = 4
}

/// <summary>Oturumun açıldığı yer.</summary>
public enum SessionKind { Web = 0, Telefon = 1 }

/// <summary>Oturumun neden bittiği.</summary>
public enum SessionEnd
{
    /// <summary>Kullanıcı çıkış yaptı.</summary>
    Cikis = 0,

    /// <summary>Süresi boyunca işlem yapılmadı.</summary>
    IslemYapilmadi = 1,

    /// <summary>Hesabın şifresi değişti.</summary>
    SifreDegisti = 2,

    /// <summary>Yönetici hesabı pasifleştirdi veya rolünü değiştirdi.</summary>
    HesapDegisti = 3
}

/// <summary>Öğrencinin cevapları işaretlediği kâğıt türü.</summary>
public enum SheetType
{
    /// <summary>Sistemin optik cevap formu (ayrı form, baloncuklar).</summary>
    [Display(Name = "Optik cevap formu")] OptikForm = 0,

    /// <summary>Öğretmenin kendi sınav kâğıdı: öğrenci şıkları soru kâğıdının üzerinde işaretler.</summary>
    [Display(Name = "Serbest sınav kâğıdı (kendi soru kâğıdınız)")] SerbestKagit = 1,

    /// <summary>Başka bir kurumun optik formu: kayıtlı şablona göre okunur.</summary>
    [Display(Name = "Kayıtlı optik şablonu (başka kurumun formu)")] KayitliSablon = 2,

    /// <summary>Word'den yapıştırılan sorular: program üstünde optik bölümü olan sınav kâğıdını hazırlar.</summary>
    [Display(Name = "Word'den yapıştır (sınav kâğıdını program hazırlar)")] WordKagidi = 3
}

/// <summary>Yanlış cevapların doğruya etkisi. Sayısal değer, kaç yanlışın bir doğruyu götürdüğüdür (0 = götürmez).</summary>
public enum ScoringMethod
{
    [Display(Name = "Yanlış cevap doğruyu götürmez")] YanlisGoturmez = 0,
    [Display(Name = "3 yanlış 1 doğruyu götürür")] UcYanlisBirDogru = 3,
    [Display(Name = "4 yanlış 1 doğruyu götürür")] DortYanlisBirDogru = 4
}

/// <summary>İptal edilen soruların puana etkisi. Sınavdaki bütün iptallere aynı kural uygulanır.</summary>
public enum CancelRule
{
    [Display(Name = "Herkes doğru yapmış sayılır")] HerkeseDogru = 0,
    [Display(Name = "Sorunun puanı diğer sorulara dağıtılır")] PuaniDagit = 1
}

public enum PaperStatus
{
    /// <summary>Sorunsuz okundu ve puanlandı.</summary>
    [Display(Name = "Okundu")] Okundu = 0,
    /// <summary>OCR/OMR belirsizliği veya mükerrer kayıt var; kullanıcının düzeltmesi gerekiyor.</summary>
    [Display(Name = "Kontrol Gerekli")] KontrolGerekli = 1,
    /// <summary>Kontrol kuyruğundan kullanıcı tarafından düzeltilip onaylandı.</summary>
    [Display(Name = "Doğrulandı")] Dogrulandi = 2
}

public enum AnswerEvaluation
{
    [Display(Name = "Doğru")] Dogru = 0,
    [Display(Name = "Yanlış")] Yanlis = 1,
    [Display(Name = "Boş")] Bos = 2,
    /// <summary>Birden fazla seçenek işaretlenmiş; yanlış sayılır.</summary>
    [Display(Name = "Çoklu İşaret")] CokluIsaret = 3,
    /// <summary>Soru iptal edildi; öğrencinin cevabı değerlendirilmez.</summary>
    [Display(Name = "İptal")] Iptal = 4
}

public enum ScanKind
{
    [Display(Name = "Cevap Anahtarı")] CevapAnahtari = 0,
    [Display(Name = "Öğrenci Kâğıdı")] OgrenciKagidi = 1
}

public enum ScanSource
{
    [Display(Name = "Manuel Giriş")] ManuelGiris = 0,
    [Display(Name = "Mobil Kamera (OMR/OCR)")] MobilKamera = 1,
    [Display(Name = "Kontrol Kuyruğu Düzeltmesi")] Duzeltme = 2,
    [Display(Name = "Web Görüntü Yükleme (OMR)")] WebGoruntu = 3
}

public static class EnumExtensions
{
    /// <summary>[Display(Name)] değerini döner; yoksa enum adını.</summary>
    public static string GetDisplayName(this Enum value) =>
        value.GetType().GetField(value.ToString())?.GetCustomAttribute<DisplayAttribute>()?.GetName()
        ?? value.ToString();
}

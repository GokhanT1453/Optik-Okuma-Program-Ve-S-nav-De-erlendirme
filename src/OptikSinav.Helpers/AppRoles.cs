namespace OptikSinav.Helpers;

/// <summary>
/// Sistem rolleri. Rol adları ASCII tutulur, ekranda DisplayName gösterilir.
/// </summary>
public static class AppRoles
{
    public const string Yonetici = "Yonetici";
    public const string OgretimElemani = "OgretimElemani";
    public const string KontrolGorevlisi = "KontrolGorevlisi";
    public const string Ogrenci = "Ogrenci";

    /// <summary>0.13 öncesinin rolü. Yeni hesaba verilmez; eskiden verilmiş hesaplar rolü değiştirilene kadar çalışır.</summary>
    public const string RaporIzleyici = "RaporIzleyici";

    /// <summary>Hesap açarken seçilebilen roller.</summary>
    public static readonly string[] Assignable = [Yonetici, OgretimElemani, KontrolGorevlisi, Ogrenci];

    public static readonly string[] All = [.. Assignable, RaporIzleyici];

    /// <summary>Derse atanabilen roller. Yönetici dersleri atar ama kendisi derste çalışmaz; öğrenci listeye girer.</summary>
    public static readonly string[] OnCourses = [OgretimElemani, KontrolGorevlisi, RaporIzleyici];

    public static string DisplayName(string role) => role switch
    {
        Yonetici => "Yönetici",
        OgretimElemani => "Öğretim Elemanı",
        KontrolGorevlisi => "Kontrol Görevlisi",
        Ogrenci => "Öğrenci",
        RaporIzleyici => "Rapor İzleyici",
        _ => role
    };

    /// <summary>Rolün ne yapabildiği; kullanıcı formunda rol seçilirken gösterilir.</summary>
    public static string Description(string role) => role switch
    {
        Yonetici => "Kurumunu ilk girişinde kendisi seçer; yalnızca o kurumun kullanıcılarını, derslerini ve işlem kayıtlarını yönetir. Sınavları ve sonuçları göremez.",
        OgretimElemani => "Atandığı derslerde sınav hazırlar, okutur, sonuçları kesinleştirir. Sınavlarını, öğrenci listesini ve konularını başka öğretim elemanı görmez.",
        KontrolGorevlisi => "Atandığı derslerin sınavlarında kâğıt okutur ve okuma hatalarını düzeltir. Anahtarı onaylayamaz, sonucu kesinleştiremez.",
        Ogrenci => "Yalnızca kendi kesinleşmiş sonuçlarını görür.",
        RaporIzleyici => "Atandığı derslerin kesinleşmiş raporlarını görür. Yeni hesaplara verilmez.",
        _ => ""
    };
}

/// <summary>
/// Yetki matrisinin politika karşılıkları:
/// <list type="bullet">
/// <item>KullaniciYonetimi (hesaplar, roller, ders ekleme ve atama, işlem kayıtları): Yönetici</item>
/// <item>DersSinavYonetimi (sınavlar, öğrenci listesi, konular, optik şablonları, anahtar onayı, kesinleştirme): Öğretim Elemanı</item>
/// <item>Okutma (kâğıt okutma, okuma hatası düzeltme): Öğretim Elemanı, Kontrol Görevlisi</item>
/// <item>RaporGoruntuleme (sınıf raporları): derse atanabilen roller</item>
/// <item>DersGoruntuleme (ders listesi ve ders sayfası): Yönetici ve derse atanabilen roller</item>
/// <item>KendiSonuclari: Öğrenci; yalnızca kendi kesinleşmiş sonuçları</item>
/// </list>
/// Yönetici yalnızca kendi kurumunu görür; sınavlara ve sonuçlara erişmez. Diğerleri rol yetkisine EK OLARAK yalnızca
/// yöneticinin atadığı derslerde çalışır; öğretim elemanı oradaki sınavlardan yalnızca kendi hazırladıklarını görür.
/// </summary>
public static class AppPolicies
{
    public const string KullaniciYonetimi = "KullaniciYonetimi";
    public const string DersSinavYonetimi = "DersSinavYonetimi";
    public const string Okutma = "Okutma";
    public const string RaporGoruntuleme = "RaporGoruntuleme";
    public const string DersGoruntuleme = "DersGoruntuleme";
    public const string KendiSonuclari = "KendiSonuclari";
}

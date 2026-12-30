# Optik Okuma ve Sınav Değerlendirme

Çoktan seçmeli sınav kâğıtlarını fotoğraftan veya taramadan okuyan, cevap anahtarıyla karşılaştırıp puanlayan ve sonuçları raporlayan Windows programı. Optik okuyucu cihaz gerekmez.

**Proje no:** GP47 · **Ders:** BLG2109 Görsel Programlama II · **Sürüm:** 0.18.0
**Ekip:** Gökhan Türkoğlu, Orhan Soydoğan · Manisa Celal Bayar Üniversitesi, Salihli Meslek Yüksekokulu, Bilgisayar Programcılığı

![Kâğıt okutma ekranı](docs/resimler/ekran-kagit-okutma.png)

## İçindekiler

- [Neler yapar](#neler-yapar)
- [Kurulum](#kurulum)
- [Beş dakikalık deneme](#beş-dakikalık-deneme)
- [SQL Server ile çalıştırma](#sql-server-ile-çalıştırma)
- [Mimari](#mimari)
- [Güvenlik](#güvenlik)
- [Testler](#testler)
- [Bilinen eksikler](#bilinen-eksikler)
- [Yapay zekâ kullanımı ve kitaplıklar](#yapay-zekâ-kullanımı-ve-kitaplıklar)

## Neler yapar

- Eğik, gölgeli veya ters çekilmiş kâğıdı düzeltir; öğrenci numarasını ve cevapları okur.
- Çift, soluk veya okunamayan işareti tahmin etmez; kâğıdı kontrol kuyruğuna alır ve öğretim elemanına sorar.
- Dört kâğıt türüyle çalışır: programın kendi optik formu, Word'den yapıştırılan sorularla hazırlanan kâğıt, öğretmenin kendi soru kâğıdı ve başka kurumların optik formları.
- A, B, C, D kitapçıkları, toplu okutma, soru iptali ve cevap anahtarını sonradan düzeltme vardır.
- Öğrenci, soru ve konu bazında rapor, kâğıt benzerliği denetimi ve Excel çıktısı verir.

| Rol | Yetkisi |
|---|---|
| Yönetici (Admin) | Kendi kurumunun kullanıcıları, rolleri, dersleri ve işlem kayıtları. Sınavları görmez. |
| Öğretim elemanı (User) | Atandığı derslerde yalnızca kendi sınavları. |
| Kontrol görevlisi | Atandığı derslerde okuma ve düzeltme. Anahtar onaylayamaz, sonuç kesinleştiremez. |
| Öğrenci | Yalnızca kendi kesinleşmiş sonucu. |

![Sınav raporu](docs/resimler/ekran-rapor.png)

## Kurulum

**Gerekenler**

- Windows 10 veya 11 (64 bit)
- Visual Studio 2026, ".NET masaüstü geliştirme" iş yüküyle
- .NET 10 SDK
- İlk derlemede internet bağlantısı (NuGet paketleri iner)
- SQL Server isteğe bağlıdır; kurulu değilse program SQLite dosyası kullanır

**1. Projeyi indirin.** Yol uzunluğu sorun çıkarmasın diye kısa adlı bir klasör seçin:

```powershell
git clone https://github.com/GokhanT1453/Optik-Okuma-Program-Ve-S-nav-De-erlendirme.git C:\OptikSinav
```

**2. Deneme hesaplarını hazırlayın.** Depoda hiçbir şifre yoktur, geçici şifreleri siz yazarsınız:

```powershell
Copy-Item C:\OptikSinav\src\OptikSinav.Desktop\appsettings.Demo.ornek.json C:\OptikSinav\src\OptikSinav.Desktop\appsettings.Demo.json
```

Oluşan `appsettings.Demo.json` dosyasını açıp `yonetici` ve `ogretmen` hesaplarının `Password` alanlarını doldurun. Şifre en az 6 karakter olmalı; büyük harf, küçük harf, rakam ve özel karakter içermelidir. Bu dosya `.gitignore` içindedir, GitHub'a gönderilmez.

Bu adım atlanırsa program hazır hesap açmaz; ilk açılışta yönetici hesabını sizin oluşturmanızı ister.

**3. Çalıştırın.** `OptikSinav.sln` dosyasını Visual Studio ile açın. Başlangıç projesi `OptikSinav.Desktop` olmalıdır (kalın yazılır). **F5**'e basın. Program veritabanını kendisi oluşturur ve giriş ekranını açar.

**4. Giriş yapın.** 2. adımda yazdığınız şifre geçicidir; program ilk girişte kendi şifrenizi belirlemenizi ister.

Deneme verileri `%LOCALAPPDATA%\OptikSinavDemoVeri` klasöründe durur. Klasör silinirse program sıfırdan başlar.

## Beş dakikalık deneme

Yazıcı ve telefon gerekmez; örnek kâğıtlar [`Ornekler`](Ornekler) klasöründedir. Hepsi bilgisayarda üretilmiştir, adlar ve numaralar uydurmadır.

1. `ogretmen` hesabıyla girin, **Sınavlar** sayfasında **Yeni Sınav**'a basın.
2. Ders olarak BIL101'i, kâğıt türü olarak "Optik cevap formu"nu seçip kaydedin, sonra **Tanımı Tamamla**'ya basın.
3. **Cevap Anahtarını Okut** ile `foto-01-cevap-anahtari.jpg` dosyasını okutun, kaydedip onaylayın. 20 soru bulunur.
4. **Öğrenci Kâğıdı Okut** ile `foto-02` dosyasını okutun: 20 doğru, 100 puan.
5. `foto-03` dosyası: 16 doğru, 2 yanlış, 2 boş, 80 puan.
6. `foto-05` dosyasında 8. sorunun işareti soluktur. Kâğıt kontrol kuyruğuna düşer; **Düzelt** ile tamamlayın.
7. **Okumayı Bitir**, sonra **Sonuçları Kesinleştir**. Rapor ve Excel aynı sayfadadır.

## SQL Server ile çalıştırma

Visual Studio'da Başlat düğmesinin yanındaki oktan uygun profili seçin:

| Profil | Sunucu |
|---|---|
| Optik Sınav - SQL Server | `.` |
| Optik Sınav - SQL Server Express | `.\SQLEXPRESS` |
| Optik Sınav - LocalDB | `(localdb)\MSSQLLocalDB` |

Bağlantı Windows hesabınızla kurulur; bağlantı dizesinde şifre yoktur. Veritabanı ilk açılışta kendiliğinden oluşur. Elle kurmak isterseniz [`Database`](Database) klasöründeki betikleri numara sırasıyla SQL Server Management Studio'da çalıştırın:

| Betik | İşi |
|---|---|
| `01_veritabani.sql` | Veritabanını oluşturur |
| `02_tablolar.sql` | 30 tablo, anahtarlar ve dizinler |
| `03_baslangic_verileri.sql` | Roller ve kurum |
| `04_test_verileri.sql` | Uydurma öğrenciler ve konular. Program SQL Server ile bir kez açıldıktan sonra çalıştırılır |
| `05_kontrol_sorgulari.sql` | Kayıtları gösterir, hiçbir şeyi değiştirmez |

ER diyagramları: [kimlik ve oturum](docs/resimler/er-1-kimlik-oturum.png), [kurum ve ders](docs/resimler/er-2-kurum-ders.png), [sınav ve değerlendirme](docs/resimler/er-3-sinav.png)

## Mimari

Başvuru yönü `UI → BLL → DAL → SQL Server` şeklindedir. Ekranlar veritabanına doğrudan erişemez; bir denetleyicide denenirse proje derlenmez. `LayerTests` bu kuralı ayrıca denetler.

![Katman diyagramı](docs/resimler/katmanlar.png)

| Proje | Görevi |
|---|---|
| `OptikSinav.Desktop` | Başlangıç projesi. WPF penceresi: sunucuyu başlatır, ekranları gösterir, yedek alır |
| `OptikSinav.UI` | Ekranlar (ASP.NET Core MVC) ve telefon uygulamasının kullandığı adresler |
| `OptikSinav.BLL` | İş kuralları: sınav akışı, yetki denetimi, raporlar, şifre ve oturum |
| `OptikSinav.DAL` | Entity Framework Core bağlamı ve veritabanı sürüm dosyaları |
| `OptikSinav.Entities` | Tablo sınıfları, puanlama ve akış kuralları |
| `OptikSinav.Helpers` | Şifre kuralları, geçici şifre üretimi, rol adları |
| `OptikSinav.Omr` | Fotoğraftan optik okuma ve optik form üretimi |
| `OptikSinav.Client` | Telefon uygulaması ile sunucu arasındaki veri tanımları |
| `OptikSinav.Tests` | Otomatik testler |

Sınavın adımları iş katmanında denetlenir; bir adım bitmeden sonrakine geçilemez:

![Sınav akışı](docs/resimler/sinav-akisi.png)

Android uygulaması ayrı bir projedir ve bu depoda yoktur. Masaüstü programı onsuz çalışır.

## Güvenlik

- **Şifre özeti:** PBKDF2-HMAC-SHA512, 100.000 tur, her hesaba ayrı 128 bit salt (ASP.NET Core Identity). Son üç şifre yeniden seçilemez.
- **Geçici şifre:** Yönetici şifre yazmaz. Program 12 karakterlik rastgele şifre üretir ve bir kez gösterir; ilk girişte değiştirmek zorunludur.
- **Şifre sıfırlama:** E-postadaki bağlantı bir kez ve 30 dakika geçerlidir. Veritabanında yalnızca SHA-256 özeti durur. İstek sınırı: 60 saniyede 1, 15 dakikada 3, 24 saatte 10.
- **Oturum:** 15 dakika işlem yapılmazsa sunucuda kapanır, son dakikada uyarı çıkar.
- **Giriş denemesi:** 5 hatalı girişte hesap 15 dakika kilitlenir.
- **Sorgular:** Entity Framework Core ile parametrelidir.

**Bu depoya eklenmeyenler:** şifreler, e-posta hesabı bilgileri, veritabanı dosyaları ve yedekleri, okutulan kâğıt görüntüleri, uygulama imza anahtarı. Bunlar `.gitignore` ile dışarıda tutulur. E-posta hesabı programın kendi ayar sayfasından girilir ve şifrelenerek saklanır.

## Testler

```powershell
dotnet test C:\OptikSinav\OptikSinav.sln -c Release
```

433 otomatik test vardır: optik okuma, puanlama, roller ve kayıt sahipliği, şifre kuralları, oturum süresi, raporlar. Testler geçici SQLite dosyalarıyla çalışır; SQL Server gerekmez. Test hesaplarının şifreleri her çalıştırmada rastgele üretilir.

## Bilinen eksikler

- Program çalışırken veritabanı bağlantısı kesilirse Türkçe hata sayfası yerine tarayıcının kendi hata sayfası çıkar.
- Veritabanında CHECK kısıtı yoktur; sınır değerleri iş katmanı denetler.
- Sayı alanına harf yazılınca çıkan uyarı İngilizcedir.
- Hesap kilitlenince çıkan ileti, o hesabın var olduğunu belli eder.
- Otomatik yedek yoktur, yedek elle alınır.

## Yapay zekâ kullanımı ve kitaplıklar

Kaynak kod, testler, SQL betikleri ve açıklama metinleri Claude (Anthropic) yapay zekâ aracıyla yazıldı. Projenin konusu, istenen özellikler, rol ve yetki kuralları, ekran tasarımı seçimleri ve telefonda, bilgisayarda yapılan denemeler ekibe aittir.

| Kitaplık | Kullanıldığı yer | Lisans |
|---|---|---|
| ASP.NET Core Identity, Entity Framework Core | Hesaplar, veri erişimi | MIT |
| SkiaSharp | Görüntü işleme | MIT |
| ZXing.Net | QR kod | Apache-2.0 |
| PdfPig | PDF okuma | Apache-2.0 |
| PDFsharp | PDF üretme | MIT |
| ClosedXML, Open XML SDK | Excel ve Word | MIT |
| Velopack | Kurulum dosyası | MIT |
| WebView2 | Pencere içindeki tarayıcı | Microsoft lisansı |
| Bootstrap, jQuery, jQuery Validation | Ekranlar | MIT |
| xUnit | Testler | Apache-2.0 |

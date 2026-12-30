namespace OptikSinav.Helpers;

/// <summary>
/// Formlardaki açılır listeler için hazır adlar. Yalnızca öneridir: listede olmayan üniversite veya bölüm
/// formdan eklenebilir. Üniversite adları Vikipedi'deki "Türkiye'deki üniversiteler listesi"nden alınmıştır (Aralık 2026).
/// </summary>
public static class AcademicCatalog
{
    public static IReadOnlyList<string> Universities { get; } = Lines("""
        Abdullah Gül Üniversitesi
        Acıbadem Üniversitesi
        Adana Alparslan Türkeş Bilim ve Teknoloji Üniversitesi
        Adıyaman Üniversitesi
        Afyon Kocatepe Üniversitesi
        Afyonkarahisar Sağlık Bilimleri Üniversitesi
        Ağrı İbrahim Çeçen Üniversitesi
        Akdeniz Üniversitesi
        Aksaray Üniversitesi
        Alanya Alaaddin Keykubat Üniversitesi
        Alanya Üniversitesi
        Altınbaş Üniversitesi
        Amasya Üniversitesi
        Anadolu Üniversitesi
        Ankara Bilim Üniversitesi
        Ankara Hacı Bayram Veli Üniversitesi
        Ankara Medipol Üniversitesi
        Ankara Müzik ve Güzel Sanatlar Üniversitesi
        Ankara Sosyal Bilimler Üniversitesi
        Ankara Üniversitesi
        Ankara Yıldırım Beyazıt Üniversitesi
        Antalya Belek Üniversitesi
        Antalya Bilim Üniversitesi
        Ardahan Üniversitesi
        Artvin Çoruh Üniversitesi
        Ataşehir Adıgüzel Meslek Yüksekokulu
        Atatürk Üniversitesi
        Atılım Üniversitesi
        Avrasya Üniversitesi
        Aydın Adnan Menderes Üniversitesi
        Bahçeşehir Üniversitesi
        Balıkesir Üniversitesi
        Bandırma Onyedi Eylül Üniversitesi
        Bartın Üniversitesi
        Başkent Üniversitesi
        Batman Üniversitesi
        Bayburt Üniversitesi
        Beykoz Üniversitesi
        Bezmialem Vakıf Üniversitesi
        Bilecik Şeyh Edebali Üniversitesi
        Bingöl Üniversitesi
        Biruni Üniversitesi
        Bitlis Eren Üniversitesi
        Boğaziçi Üniversitesi
        Bolu Abant İzzet Baysal Üniversitesi
        Burdur Mehmet Akif Ersoy Üniversitesi
        Bursa Teknik Üniversitesi
        Bursa Uludağ Üniversitesi
        Çağ Üniversitesi
        Çanakkale Onsekiz Mart Üniversitesi
        Çankaya Üniversitesi
        Çankırı Karatekin Üniversitesi
        Çukurova Üniversitesi
        Demiroğlu Bilim Üniversitesi
        Dicle Üniversitesi
        Doğuş Üniversitesi
        Dokuz Eylül Üniversitesi
        Düzce Üniversitesi
        Ege Üniversitesi
        Erciyes Üniversitesi
        Erzincan Binali Yıldırım Üniversitesi
        Erzurum Teknik Üniversitesi
        Eskişehir Osmangazi Üniversitesi
        Eskişehir Teknik Üniversitesi
        Fatih Sultan Mehmet Üniversitesi
        Fenerbahçe Üniversitesi
        Fırat Üniversitesi
        Galatasaray Üniversitesi
        Gazi Üniversitesi
        Gaziantep İslam Bilim ve Teknoloji Üniversitesi
        Gaziantep Üniversitesi
        Gebze Teknik Üniversitesi
        Giresun Üniversitesi
        Gümüşhane Üniversitesi
        Hacettepe Üniversitesi
        Hakkari Üniversitesi
        Haliç Üniversitesi
        Harran Üniversitesi
        Hasan Kalyoncu Üniversitesi
        Hatay Mustafa Kemal Üniversitesi
        Hitit Üniversitesi
        Iğdır Üniversitesi
        Isparta Uygulamalı Bilimler Üniversitesi
        Işık Üniversitesi
        İbn Haldun Üniversitesi
        İhsan Doğramacı Bilkent Üniversitesi
        İnönü Üniversitesi
        İskenderun Teknik Üniversitesi
        İstanbul 29 Mayıs Üniversitesi
        İstanbul Arel Üniversitesi
        İstanbul Atlas Üniversitesi
        İstanbul Aydın Üniversitesi
        İstanbul Beykent Üniversitesi
        İstanbul Bilgi Üniversitesi
        İstanbul Esenyurt Üniversitesi
        İstanbul Galata Üniversitesi
        İstanbul Gedik Üniversitesi
        İstanbul Gelişim Üniversitesi
        İstanbul Kent Üniversitesi
        İstanbul Kültür Üniversitesi
        İstanbul Medeniyet Üniversitesi
        İstanbul Medipol Üniversitesi
        İstanbul Nişantaşı Üniversitesi
        İstanbul Okan Üniversitesi
        İstanbul Rumeli Üniversitesi
        İstanbul Sabahattin Zaim Üniversitesi
        İstanbul Sağlık ve Sosyal Bilimler Meslek Yüksekokulu
        İstanbul Sağlık ve Teknoloji Üniversitesi
        İstanbul Şişli Meslek Yüksekokulu
        İstanbul Teknik Üniversitesi
        İstanbul Ticaret Üniversitesi
        İstanbul Topkapı Üniversitesi
        İstanbul Üniversitesi
        İstanbul Üniversitesi-Cerrahpaşa
        İstanbul Yeni Yüzyıl Üniversitesi
        İstinye Üniversitesi
        İzmir Bakırçay Üniversitesi
        İzmir Demokrasi Üniversitesi
        İzmir Ekonomi Üniversitesi
        İzmir Kâtip Çelebi Üniversitesi
        İzmir Kavram Meslek Yüksekokulu
        İzmir Tınaztepe Üniversitesi
        İzmir Yüksek Teknoloji Enstitüsü
        Jandarma ve Sahil Güvenlik Akademisi
        Kadir Has Üniversitesi
        Kafkas Üniversitesi
        Kahramanmaraş İstiklal Üniversitesi
        Kahramanmaraş Sütçü İmam Üniversitesi
        Kapadokya Üniversitesi
        Karabük Üniversitesi
        Karadeniz Teknik Üniversitesi
        Karamanoğlu Mehmetbey Üniversitesi
        Kastamonu Üniversitesi
        Kayseri Üniversitesi
        Kırıkkale Üniversitesi
        Kırklareli Üniversitesi
        Kırşehir Ahi Evran Üniversitesi
        Kilis 7 Aralık Üniversitesi
        Kocaeli Sağlık ve Teknoloji Üniversitesi
        Kocaeli Üniversitesi
        Koç Üniversitesi
        Konya Gıda ve Tarım Üniversitesi
        Konya Teknik Üniversitesi
        KTO Karatay Üniversitesi
        Kütahya Dumlupınar Üniversitesi
        Kütahya Sağlık Bilimleri Üniversitesi
        Lokman Hekim Üniversitesi
        Malatya Turgut Özal Üniversitesi
        Maltepe Üniversitesi
        Manisa Celal Bayar Üniversitesi
        Mardin Artuklu Üniversitesi
        Marmara Üniversitesi
        MEF Üniversitesi
        Mersin Üniversitesi
        Milli Savunma Üniversitesi
        Mimar Sinan Güzel Sanatlar Üniversitesi
        Mudanya Üniversitesi
        Muğla Sıtkı Koçman Üniversitesi
        Munzur Üniversitesi
        Muş Alparslan Üniversitesi
        Necmettin Erbakan Üniversitesi
        Nevşehir Hacı Bektaş Veli Üniversitesi
        Niğde Ömer Halisdemir Üniversitesi
        Nuh Naci Yazgan Üniversitesi
        Ondokuz Mayıs Üniversitesi
        Ordu Üniversitesi
        Orta Doğu Teknik Üniversitesi
        Osmaniye Korkut Ata Üniversitesi
        Ostim Teknik Üniversitesi
        Özyeğin Üniversitesi
        Pamukkale Üniversitesi
        Piri Reis Üniversitesi
        Polis Akademisi
        Recep Tayyip Erdoğan Üniversitesi
        Sabancı Üniversitesi
        Sağlık Bilimleri Üniversitesi
        Sakarya Uygulamalı Bilimler Üniversitesi
        Sakarya Üniversitesi
        Samsun Üniversitesi
        Sanko Üniversitesi
        Selçuk Üniversitesi
        Siirt Üniversitesi
        Sinop Üniversitesi
        Sivas Bilim ve Teknoloji Üniversitesi
        Sivas Cumhuriyet Üniversitesi
        Süleyman Demirel Üniversitesi
        Şırnak Üniversitesi
        Tarsus Üniversitesi
        TED Üniversitesi
        Tekirdağ Namık Kemal Üniversitesi
        TOBB Ekonomi ve Teknoloji Üniversitesi
        Tokat Gaziosmanpaşa Üniversitesi
        Toros Üniversitesi
        Trabzon Üniversitesi
        Trakya Üniversitesi
        Türk Hava Kurumu Üniversitesi
        Türk-Alman Üniversitesi
        Türk-Japon Bilim ve Teknoloji Üniversitesi
        Ufuk Üniversitesi
        Uşak Üniversitesi
        Üsküdar Üniversitesi
        Van Yüzüncü Yıl Üniversitesi
        Yalova Üniversitesi
        Yaşar Üniversitesi
        Yeditepe Üniversitesi
        Yıldız Teknik Üniversitesi
        Yozgat Bozok Üniversitesi
        Yüksek İhtisas Üniversitesi
        Zonguldak Bülent Ecevit Üniversitesi
        """);

    /// <summary>Sık kullanılan önlisans programları ve lisans bölümleri.</summary>
    public static IReadOnlyList<string> Departments { get; } = Lines("""
        Acil Yardım ve Afet Yönetimi
        Adalet
        Ağız ve Diş Sağlığı
        Ameliyathane Hizmetleri
        Anestezi
        Antrenörlük Eğitimi
        Arkeoloji
        Aşçılık
        Bahçe Bitkileri
        Bankacılık ve Finans
        Bankacılık ve Sigortacılık
        Beden Eğitimi ve Spor Öğretmenliği
        Beslenme ve Diyetetik
        Bilgi Güvenliği Teknolojisi
        Bilgisayar Destekli Tasarım ve Animasyon
        Bilgisayar Mühendisliği
        Bilgisayar Programcılığı
        Bilgisayar Teknolojisi ve Bilişim Sistemleri
        Bilgisayar ve Öğretim Teknolojileri Öğretmenliği
        Bilişim Sistemleri Mühendisliği
        Bitki Koruma
        Biyoloji
        Biyomedikal Cihaz Teknolojisi
        Biyomedikal Mühendisliği
        Biyomühendislik
        Büro Yönetimi ve Yönetici Asistanlığı
        Coğrafya
        Çağrı Merkezi Hizmetleri
        Çevre Koruma ve Kontrol
        Çevre Mühendisliği
        Çocuk Gelişimi
        Diş Hekimliği
        Dış Ticaret
        Diyaliz
        Ebelik
        Eczacılık
        Eczane Hizmetleri
        Ekonometri
        Elektrik
        Elektrik-Elektronik Mühendisliği
        Elektronik Haberleşme Teknolojisi
        Elektronik Teknolojisi
        Elektronik ve Haberleşme Mühendisliği
        Endüstri Mühendisliği
        Endüstriyel Tasarım
        Ergoterapi
        Felsefe
        Fen Bilgisi Öğretmenliği
        Fizik
        Fizyoterapi
        Fizyoterapi ve Rehabilitasyon
        Gastronomi ve Mutfak Sanatları
        Gazetecilik
        Gemi Makineleri İşletme Mühendisliği
        Gıda Mühendisliği
        Gıda Teknolojisi
        Görsel İletişim Tasarımı
        Grafik Tasarımı
        Halkla İlişkiler ve Reklamcılık
        Halkla İlişkiler ve Tanıtım
        Harita Mühendisliği
        Harita ve Kadastro
        Hemşirelik
        Hukuk
        İç Mekân Tasarımı
        İç Mimarlık
        İklimlendirme ve Soğutma Teknolojisi
        İktisat
        İlahiyat
        İlk ve Acil Yardım
        İlköğretim Matematik Öğretmenliği
        İngiliz Dili ve Edebiyatı
        İngilizce Öğretmenliği
        İnsan Kaynakları Yönetimi
        İnşaat Mühendisliği
        İnşaat Teknolojisi
        İnternet ve Ağ Teknolojileri
        İstatistik
        İş Sağlığı ve Güvenliği
        İşletme
        İşletme Yönetimi
        Jeoloji Mühendisliği
        Kamu Yönetimi
        Kimya
        Kimya Mühendisliği
        Kimya Teknolojisi
        Laborant ve Veteriner Sağlık
        Lojistik
        Lojistik Yönetimi
        Maden Mühendisliği
        Makine
        Makine Mühendisliği
        Maliye
        Matematik
        Mekatronik
        Mekatronik Mühendisliği
        Metalurji ve Malzeme Mühendisliği
        Mimarlık
        Moda Tasarımı
        Moleküler Biyoloji ve Genetik
        Muhasebe ve Vergi Uygulamaları
        Mütercim-Tercümanlık
        Odyoloji
        Odyometri
        Okul Öncesi Öğretmenliği
        Optisyenlik
        Otel, Lokanta ve İkram Hizmetleri
        Otomotiv Mühendisliği
        Otomotiv Teknolojisi
        Özel Eğitim Öğretmenliği
        Özel Güvenlik ve Koruma
        Pazarlama
        Peyzaj Mimarlığı
        Psikoloji
        Radyo, Televizyon ve Sinema
        Radyo ve Televizyon Teknolojisi
        Rehberlik ve Psikolojik Danışmanlık
        Rekreasyon
        Sağlık Kurumları İşletmeciliği
        Sağlık Yönetimi
        Sanat Tarihi
        Sınıf Öğretmenliği
        Sivil Hava Ulaştırma İşletmeciliği
        Sivil Havacılık Kabin Hizmetleri
        Siyaset Bilimi ve Kamu Yönetimi
        Siyaset Bilimi ve Uluslararası İlişkiler
        Sosyal Bilgiler Öğretmenliği
        Sosyal Güvenlik
        Sosyal Hizmet
        Sosyal Hizmetler
        Sosyoloji
        Spor Yöneticiliği
        Şehir ve Bölge Planlama
        Tarih
        Tarım Ekonomisi
        Tarım Makineleri ve Teknolojileri Mühendisliği
        Tarla Bitkileri
        Tekstil Mühendisliği
        Tekstil Teknolojisi
        Tıbbi Dokümantasyon ve Sekreterlik
        Tıbbi Görüntüleme Teknikleri
        Tıbbi Laboratuvar Teknikleri
        Tıp
        Toprak Bilimi ve Bitki Besleme
        Turist Rehberliği
        Turizm İşletmeciliği
        Turizm ve Otel İşletmeciliği
        Türk Dili ve Edebiyatı
        Türkçe Öğretmenliği
        Uçak Mühendisliği
        Uçak Teknolojisi
        Uluslararası İlişkiler
        Uluslararası Ticaret ve Lojistik
        Uluslararası Ticaret ve Finansman
        Veri Bilimi ve Analitiği
        Veteriner
        Web Tasarımı ve Kodlama
        Yapay Zekâ Mühendisliği
        Yapay Zekâ Operatörlüğü
        Yapı Denetimi
        Yaşlı Bakımı
        Yazılım Mühendisliği
        Yerel Yönetimler
        Yiyecek ve İçecek İşletmeciliği
        Yönetim Bilişim Sistemleri
        Ziraat Mühendisliği
        Zootekni
        """);

    private static IReadOnlyList<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

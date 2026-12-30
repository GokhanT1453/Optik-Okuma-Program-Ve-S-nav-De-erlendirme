using System.Text.Json;
using System.Text.Json.Serialization;

namespace OptikSinav.Omr.Templates;

/// <summary>Kâğıdın fotoğrafta nasıl bulunduğu.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AnchorMode>))]
public enum AnchorMode
{
    /// <summary>Formun köşelerindeki dolu kareler (siyah işaretler).</summary>
    CornerMarks,

    /// <summary>Kâğıdın kendi kenarları (koyu zemin üzerinde çekim) veya tarayıcı görüntüsünün sınırları.</summary>
    PaperCorners
}

[JsonConverter(typeof(JsonStringEnumConverter<RegionType>))]
public enum RegionType
{
    /// <summary>Cevap yuvarlakları bloğu.</summary>
    Answers,

    /// <summary>Öğrenci numarası işaretleme ızgarası (her hane için 0-9).</summary>
    StudentNumber,

    /// <summary>El yazısı ad-soyad alanı (OCR / insan kontrolü için kırpılır).</summary>
    Name,

    /// <summary>Kitapçık türü / soru grubu yuvarlakları (tek sıra: A B C D).</summary>
    Booklet
}

/// <summary>
/// Başka bir kurumun / yayınevinin optik formunun şablonu. Boş formun fotoğrafından düzleştirilmiş görüntü
/// ("şablon görüntüsü", <see cref="Width"/>×<see cref="Height"/> piksel) üzerinde tanımlanır; tüm koordinatlar bu
/// görüntünün pikselleridir. Okumada fotoğraftaki 4 dayanak noktası bulunur ve şablon üzerine eşlenir.
/// </summary>
public sealed class OmrTemplate
{
    public int Width { get; set; }
    public int Height { get; set; }
    public AnchorMode Anchor { get; set; }

    /// <summary>Şablon görüntüsünde 4 dayanak noktası: sol üst, sağ üst, sağ alt, sol alt.</summary>
    public List<PointMm> Anchors { get; set; } = [];

    /// <summary>Köşe işaretli formda işaretin şablondaki kenar uzunluğu.</summary>
    public double AnchorMarkerSize { get; set; }

    /// <summary>Kalem izinin arandığı kanal. Renkli baskılı formlarda baskının kaybolduğu kanal seçilir.</summary>
    public InkChannel Ink { get; set; }

    public List<TemplateRegion> Regions { get; set; } = [];

    /// <summary>Yuvarlakların hangi oturtma yöntemiyle hesaplandığı (<see cref="TemplateBuilder.CurrentFit"/>); eski kayıtlarda 0.</summary>
    public int FitVersion { get; set; }

    [JsonIgnore]
    public IEnumerable<TemplateRegion> BubbleRegions => Regions.Where(r => r.Type != RegionType.Name && r.Bubbles.Count > 0);

    /// <summary>En büyük soru numarası (formdaki toplam soru).</summary>
    [JsonIgnore]
    public int QuestionCount => Regions.Where(r => r.Type == RegionType.Answers && r.Bubbles.Count > 0)
        .Select(r => r.FirstQuestion + r.ItemCount - 1).DefaultIfEmpty(0).Max();

    [JsonIgnore]
    public int OptionCount => Regions.Where(r => r.Type == RegionType.Answers && r.Bubbles.Count > 0)
        .Select(r => r.ChoiceCount).DefaultIfEmpty(0).Max();

    /// <summary>Formda kitapçık türü alanı tanımlı mı? Değilse tür, kâğıt okutulurken elle seçilir.</summary>
    [JsonIgnore]
    public bool HasBooklet => Regions.Any(r => r.Type == RegionType.Booklet && r.Bubbles.Count > 0);

    /// <summary>Okumaya hazır: en az bir cevap bloğu tanımlı ve yuvarlakları hesaplanmış.</summary>
    [JsonIgnore]
    public bool IsUsable => Regions.Any(r => r.Type == RegionType.Answers && r.Bubbles.Count > 0);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static OmrTemplate FromJson(string json) =>
        JsonSerializer.Deserialize<OmrTemplate>(json, Json) ?? throw new OmrException("Şablon verisi bozuk.");
}

/// <summary>
/// Şablon üzerinde dikdörtgen bir alan. Yuvarlak ızgaraları için satır × sütun hücreye bölünür; her hücrenin
/// ortasındaki yuvarlak, boş formdaki basılı yuvarlağa oturtularak <see cref="Bubbles"/> listesine yazılır.
/// </summary>
public sealed class TemplateRegion
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public RegionType Type { get; set; }

    /// <summary>İsteğe bağlı ad (ör. "Türkçe", "Matematik").</summary>
    public string? Label { get; set; }

    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }

    public int Rows { get; set; }
    public int Columns { get; set; }

    /// <summary>
    /// true: her satır bir öğe (soru / hane), seçenekler yan yana (A B C D E veya 0 1 … 9).
    /// false: her sütun bir öğe, seçenekler alt alta. Öğrenci numarası ızgaraları genellikle false'tur.
    /// </summary>
    public bool ChoicesAcross { get; set; } = true;

    /// <summary>Cevap bloğunda ilk sorunun numarası.</summary>
    public int FirstQuestion { get; set; } = 1;

    /// <summary>Cevap bloğunun şık harfleri.</summary>
    public string Options { get; set; } = "ABCDE";

    /// <summary>Oturtulmuş yuvarlak yarıçapları (şablon pikseli).</summary>
    public double BubbleRx { get; set; }
    public double BubbleRy { get; set; }

    public List<TemplateBubble> Bubbles { get; set; } = [];

    /// <summary>Basılı bir çerçevenin üzerine oturan yuvarlakların oranı (0-1). Yalnızca hazırlanırken hesaplanır.</summary>
    [JsonIgnore] public double FitQuality { get; set; } = 1;

    [JsonIgnore] public int ItemCount => ChoicesAcross ? Rows : Columns;
    [JsonIgnore] public int ChoiceCount => ChoicesAcross ? Columns : Rows;
    [JsonIgnore] public double CellW => Columns > 0 ? W / Columns : W;
    [JsonIgnore] public double CellH => Rows > 0 ? H / Rows : H;
}

/// <summary>
/// Bir yuvarlak. Cevap bloğunda Item = soru numarası (mutlak), Choice = şık indeksi;
/// öğrenci numarasında Item = hane sırası (0'dan), Choice = rakam (0-9); kitapçık türünde Item = 0, Choice = harf indeksi.
/// </summary>
public sealed class TemplateBubble
{
    public double X { get; set; }
    public double Y { get; set; }
    public int Item { get; set; }
    public int Choice { get; set; }

    /// <summary>Boş formda bu yuvarlağın iç bölgesindeki koyuluk (yuvarlak içine basılı harf vb.); okumada çıkarılır.</summary>
    public double BlankFill { get; set; }
}

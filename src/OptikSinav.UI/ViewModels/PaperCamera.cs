using System.Text.Json;
using OptikSinav.Client;
using OptikSinav.Entities;
using OptikSinav.Omr;
using OptikSinav.Omr.Templates;
using OptikSinav.BLL.Freeform;

namespace OptikSinav.UI.ViewModels;

/// <summary>
/// Telefondaki çerçeveli kameranın bir kâğıt türü için ayarı (wwwroot/js/paper-camera.js ve Android uygulaması kullanır): çerçevenin oranı,
/// köşe işaretlerinin yeri, kaç sayfa çekileceği ve kullanıcıya gösterilecek kısa yönerge.
/// </summary>
public sealed record PaperCamera(string InputId, double Width, double Height, string Tip)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Çekilecek sayfa sayısı; 0 ise önceden bilinmiyor, kullanıcı "Bitir" diyene kadar sürer.</summary>
    public int Pages { get; init; } = 1;
    public IReadOnlyList<CameraMark> Marks { get; init; } = [];

    /// <summary>Formun yönü önceden bilinmiyor: kullanıcı çerçeveyi yatay / dikey çevirebilir.</summary>
    public bool CanTurn { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, Web);

    /// <summary>Android uygulamasının kendi kamera ekranı için aynı ayar.</summary>
    public CameraFrame ToFrame() => new(Width, Height, Pages, Tip, CanTurn, Marks);

    /// <summary>Sınavın kâğıt türüne göre (kayıtlı şablonda sınavın FormTemplate'i yüklenmiş olmalıdır).</summary>
    public static PaperCamera For(Exam exam, string inputId, int pages) => exam.SheetType switch
    {
        SheetType.SerbestKagit when FreeformService.MapOf(exam) is { FromCamera: true } map =>
            new(inputId, map.CameraPages[0].Width, map.CameraPages[0].Height, "Kâğıdın dört kenarı da görünsün.") { Pages = pages },
        SheetType.SerbestKagit => A4(inputId, "Köşelerdeki siyah kareler ve sol kenardaki QR kod görünsün.",
            FreeformLayout.MarkerCenters, FreeformLayout.MarkerSize) with { Pages = pages },
        SheetType.KayitliSablon when exam.FormTemplate is { } t => For(OmrTemplate.FromJson(t.TemplateJson), inputId),
        SheetType.KayitliSablon => Unknown(inputId),
        SheetType.WordKagidi => A4(inputId, "Yalnızca ilk sayfayı çekin; dört köşedeki siyah kareler görünsün.", FreeformLayout.MarkerCenters, FreeformLayout.MarkerSize),
        _ => A4(inputId, "Dört köşedeki siyah kareler görünsün.", FormLayout.MarkerCenters, FormLayout.MarkerSize)
    };

    public static PaperCamera For(OmrTemplate t, string inputId)
    {
        if (t.Width <= 0 || t.Height <= 0) return Unknown(inputId);
        if (t.Anchor != AnchorMode.CornerMarks) return new(inputId, t.Width, t.Height, "Kâğıdın dört kenarı da görünsün.");
        return new(inputId, t.Width, t.Height, "Dört köşedeki siyah kareler görünsün.")
        {
            Marks = ToMarks(t.Anchors, t.AnchorMarkerSize, t.Width, t.Height)
        };
    }

    /// <summary>Henüz tanımlanmamış form (yeni şablon).</summary>
    public static PaperCamera Unknown(string inputId) =>
        new(inputId, FormLayout.PageWidth, FormLayout.PageHeight, "Kâğıdın dört kenarı da görünsün.") { CanTurn = true };

    private static PaperCamera A4(string inputId, string tip, IReadOnlyList<PointMm> centers, double size) =>
        new(inputId, FormLayout.PageWidth, FormLayout.PageHeight, tip) { Marks = ToMarks(centers, size, FormLayout.PageWidth, FormLayout.PageHeight) };

    private static List<CameraMark> ToMarks(IEnumerable<PointMm> centers, double size, double width, double height) =>
        centers.Select(c => new CameraMark(Share(c.X - size / 2, width), Share(c.Y - size / 2, height), Share(size, width), Share(size, height))).ToList();

    private static double Share(double value, double whole) => Math.Round(value / whole, 4);
}

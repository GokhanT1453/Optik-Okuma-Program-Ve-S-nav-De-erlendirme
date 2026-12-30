using OptikSinav.Entities;
namespace OptikSinav.BLL.Workflow;

public enum ExamAction
{
    TanimiDuzenle,
    TanimiTamamla,
    AnahtarOkut,
    AnahtarOnayla,
    AnahtariYenidenAc,
    AnahtarDuzelt,
    KagitOkut,
    KagitDuzelt,
    OkumayiBitir,
    OkumayaDon,
    Kesinlestir
}

/// <summary>İş akışı kuralına aykırı bir işlem denendiğinde fırlatılır.</summary>
public class WorkflowException(string message) : Exception(message);

/// <summary>
/// Sınav iş akışının durum makinesi. "Bir işlem tamamlanmadan diğer adıma geçilemez" kuralı burada uygulanır.
/// Kurallar SUNUCU tarafında denetlenir; arayüzde butonu gizlemek tek başına yeterli kabul edilmez.
/// Veriye bağlı ön koşullar (ör. "anahtar okutulmuş mu", "kontrol bekleyen kâğıt var mı") ayrıca
/// ExamProcessingService içinde denetlenir.
/// </summary>
public static class ExamWorkflow
{
    private sealed record Rule(ExamStatus[] AllowedFrom, ExamStatus? Next, string Description);

    private static readonly Dictionary<ExamAction, Rule> Rules = new()
    {
        [ExamAction.TanimiDuzenle] = new([ExamStatus.Taslak, ExamStatus.AnahtarBekleniyor], null,
            "Sınav tanımı yalnızca cevap anahtarı onaylanmadan önce düzenlenebilir."),
        [ExamAction.TanimiTamamla] = new([ExamStatus.Taslak], ExamStatus.AnahtarBekleniyor,
            "Sınav tanımı yalnızca Taslak durumunda tamamlanabilir."),
        [ExamAction.AnahtarOkut] = new([ExamStatus.AnahtarBekleniyor], null,
            "Cevap anahtarı yalnızca sınav tanımı tamamlandıktan sonra ve onaydan önce okutulabilir."),
        [ExamAction.AnahtarOnayla] = new([ExamStatus.AnahtarBekleniyor], ExamStatus.AnahtarOnaylandi,
            "Cevap anahtarı yalnızca 'Anahtar Bekleniyor' durumunda onaylanabilir."),
        [ExamAction.AnahtariYenidenAc] = new([ExamStatus.AnahtarOnaylandi], ExamStatus.AnahtarBekleniyor,
            "Cevap anahtarı yalnızca öğrenci kâğıdı okutulmaya başlanmadan yeniden açılabilir."),
        [ExamAction.AnahtarDuzelt] = new([ExamStatus.AnahtarOnaylandi, ExamStatus.OkumaDevamEdiyor, ExamStatus.KontrolBekliyor], null,
            "Anahtar düzeltme ve soru iptali, anahtar onaylandıktan sonra ve sonuçlar kesinleşmeden önce yapılabilir."),
        [ExamAction.KagitOkut] = new([ExamStatus.AnahtarOnaylandi, ExamStatus.OkumaDevamEdiyor], ExamStatus.OkumaDevamEdiyor,
            "Öğrenci kâğıtları yalnızca cevap anahtarı onaylandıktan sonra okutulabilir."),
        [ExamAction.KagitDuzelt] = new([ExamStatus.OkumaDevamEdiyor, ExamStatus.KontrolBekliyor], null,
            "Kâğıtlar yalnızca okuma veya kontrol aşamasında düzeltilebilir."),
        [ExamAction.OkumayiBitir] = new([ExamStatus.OkumaDevamEdiyor], ExamStatus.KontrolBekliyor,
            "Okuma yalnızca 'Okuma Devam Ediyor' durumunda bitirilebilir."),
        [ExamAction.OkumayaDon] = new([ExamStatus.KontrolBekliyor], ExamStatus.OkumaDevamEdiyor,
            "Okumaya yalnızca kontrol aşamasından dönülebilir."),
        [ExamAction.Kesinlestir] = new([ExamStatus.KontrolBekliyor], ExamStatus.Kesinlesti,
            "Sonuçlar yalnızca okuma bitirilip kontrol aşamasına geçildikten sonra kesinleştirilebilir.")
    };

    /// <summary>Arayüzdeki adım göstergesi için durum sırası.</summary>
    public static IReadOnlyList<ExamStatus> Steps { get; } = Enum.GetValues<ExamStatus>();

    public static bool CanPerform(ExamStatus current, ExamAction action) =>
        Rules[action].AllowedFrom.Contains(current);

    /// <summary>İşleme izin verilmiyorsa <see cref="WorkflowException"/> fırlatır; veriliyorsa yeni durumu döner.</summary>
    public static ExamStatus Apply(ExamStatus current, ExamAction action)
    {
        var rule = Rules[action];
        if (!rule.AllowedFrom.Contains(current))
        {
            throw new WorkflowException(current == ExamStatus.Kesinlesti
                ? "Sınavın sonuçları kesinleşti; artık hiçbir değişiklik yapılamaz."
                : $"{rule.Description} (Mevcut durum: {current.GetDisplayName()})");
        }

        return rule.Next ?? current;
    }
}

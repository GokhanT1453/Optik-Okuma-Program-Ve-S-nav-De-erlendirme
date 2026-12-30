using System.Text.Json;
using OptikSinav.Omr;

namespace OptikSinav.BLL.Freeform;

/// <summary>
/// Serbest sınav kâğıdının soru haritası: hangi sorunun hangi şıkkı, hangi sayfada, nerede (mm).
/// Kamerayla çekilen boş kâğıttan (<see cref="QuestionPaperService"/>) veya öğretmenin PDF'inden (<see cref="QuestionMapExtractor"/>)
/// çıkarılır; Exams.FreeformMapJson sütununda saklanır.
/// </summary>
public sealed class FreeformMap
{
    public int PageCount { get; set; }
    public List<FreeformQuestion> Questions { get; set; } = [];

    /// <summary>Haritayı geçersiz kılan sorunlar (ör. şıkları bulunamayan soru). Boşsa okutmaya hazırdır.</summary>
    public List<string> Errors { get; set; } = [];

    /// <summary>Okumayı engellemeyen uyarılar (ör. kenar boşluğunda metin, şık sayısı farkı).</summary>
    public List<string> Warnings { get; set; } = [];

    /// <summary>Boş kopyası okutulmuş (referansı hazır) sayfalar.</summary>
    public List<int> BaselinePages { get; set; } = [];

    /// <summary>Öğrenci listesiyle basıldıysa kopya no → öğrenci eşlemesi.</summary>
    public List<RosterEntry> Roster { get; set; } = [];

    /// <summary>Kamerayla kaydedilmiş sayfalar; PDF'ten gelen haritada boştur.</summary>
    public List<CameraPage> CameraPages { get; set; } = [];

    /// <summary>Kamerayla kaydedilmiş kâğıtta el yazısı ad ve numaranın yeri (isteğe bağlı).</summary>
    public MapArea? NameArea { get; set; }
    public MapArea? NumberArea { get; set; }

    /// <summary>Kâğıt karekodsuz: öğrenci kâğıtları baskısından tanınır, kopya numarası ve öğrenci listesi yoktur.</summary>
    public bool FromCamera => CameraPages.Count > 0;

    public int QuestionCount => Questions.Count;
    public bool IsValid => Errors.Count == 0 && Questions.Count > 0;
    public bool BaselineComplete => PageCount > 0 && Enumerable.Range(1, PageCount).All(BaselinePages.Contains);

    public IReadOnlyList<OptionBox> ToOptionBoxes() =>
        Questions.SelectMany((q, i) => q.Options.Select(o => new OptionBox(i, o.Letter, o.Page, new RectMm(o.X, o.Y, o.W, o.H))))
            .ToList();

    /// <summary>
    /// Kamerayla kaydedilmiş kâğıdın sorularını basılı numaralarına göre sıralar. Numarası okunamayan veya birden çok soruda geçen
    /// (yanlış okunmuş ya da bölüm başında 1'den başlamış) soru, sayfadaki bir önceki sorunun ardında kalır. Numara hiç
    /// okunamadıysa sıra değişmez.
    /// </summary>
    public void SortByPrintedNumber()
    {
        var repeated = Questions.GroupBy(q => q.Printed).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        double? Own(FreeformQuestion q) => repeated.Contains(q.Printed) ? null : q.Printed;

        var keys = new double[Questions.Count];
        for (var i = 0; i < Questions.Count; i++)
        {
            var page = Questions[i].Options[0].Page;
            var firstOnPage = i == 0 || Questions[i - 1].Options[0].Page != page;
            keys[i] = Own(Questions[i])
                      ?? (firstOnPage ? Questions.Skip(i).TakeWhile(q => q.Options[0].Page == page).Select(Own).FirstOrDefault(n => n is not null) - 0.5 : null)
                      ?? (i > 0 ? keys[i - 1] : 0);
        }
        Questions = [.. Questions.Select((q, i) => (q, i)).OrderBy(x => keys[x.i]).Select(x => x.q)];
    }

    public RosterEntry? StudentForCopy(int copyNo) => Roster.FirstOrDefault(r => r.CopyNo == copyNo);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static FreeformMap? FromJson(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<FreeformMap>(json, Json);
}

public sealed class FreeformQuestion
{
    /// <summary>Sorunun sınavdaki sırası, 1'den (cevaplar bu sırayla tutulur).</summary>
    public int Number { get; set; }

    /// <summary>Kamerayla kaydedilmiş kâğıtta sorunun başında basılı numara; okunamadıysa null. Sıra buna göre kurulur.</summary>
    public int? Printed { get; set; }
    public List<FreeformOption> Options { get; set; } = [];

    /// <summary>Kamerayla kaydedilmiş kâğıtta öğretmenin ekranda işaretlediği doğru şık.</summary>
    public char? Answer { get; set; }
}

/// <summary>Kamerayla kaydedilmiş sayfa: düzleştirilmiş görüntünün dosya adı ve boyutu (mm).</summary>
public sealed class CameraPage
{
    public string File { get; set; } = string.Empty;
    public double Width { get; set; }
    public double Height { get; set; }
}

/// <summary>Sayfada bir dikdörtgen (sayfa 1'den, mm).</summary>
public sealed class MapArea
{
    public int Page { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
}

/// <summary>Şık harfinin ("A)") sayfadaki kutusu, sol üst köşe orijinli mm.</summary>
public sealed class FreeformOption
{
    public char Letter { get; set; }
    public int Page { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
}

public sealed class RosterEntry
{
    public int CopyNo { get; set; }
    public string StudentNumber { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
}

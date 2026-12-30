namespace OptikSinav.Omr;

/// <summary>
/// Yuvarlak doluluk oranlarını işarete çeviren ortak kurallar (sistemin optik formu ve kayıtlı şablonlar aynı kuralları kullanır).
/// </summary>
internal static class MarkClassifier
{
    // Doluluk eşikleri (yuvarlağın iç bölgesindeki koyu piksel oranı)
    public const double FilledThreshold = 0.50;
    public const double EmptyThreshold = 0.20;
    private const double CompetingMarkThreshold = 0.30;

    /// <summary>
    /// Bir sorunun (veya hanenin) seçeneklerinin doluluk oranlarını sınıflandırır. Dönüş: seçenek indeksi (≥0) ya da
    /// işaret karakterinin negatifi (-'-' boş, -'*' çoklu, -'?' belirsiz) ve netlik payı.
    /// </summary>
    /// <param name="emptyLimit">Bu değere kadar doluluk boş sayılır; yuvarlak içine harf basılı formlarda biraz yükseltilebilir.</param>
    public static (int Mark, double Margin) Classify(IReadOnlyList<double> fills, double emptyLimit = EmptyThreshold)
    {
        var filled = 0;
        var best = -1;
        double bestFill = 0, second = 0;
        for (var i = 0; i < fills.Count; i++)
        {
            if (fills[i] >= FilledThreshold) filled++;
            if (fills[i] > bestFill) { second = bestFill; bestFill = fills[i]; best = i; }
            else if (fills[i] > second) second = fills[i];
        }

        if (filled >= 2) return (-'*', Math.Min(second, 1) - FilledThreshold + 0.5);
        if (filled == 1)
        {
            // Yanında yarım işaret / silinmiş iz varsa tahmin yapılmaz.
            if (second >= Math.Max(CompetingMarkThreshold, emptyLimit)) return (-'?', 0);
            return (best, (bestFill - second) * 1.2);
        }
        if (bestFill > emptyLimit) return (-'?', 0);
        return (-'-', 1 - bestFill / emptyLimit * 0.5);
    }


    /// <summary>Hane rakamlarından numara: baştaki/sondaki boş haneler atılır, aradaki boş hane '?' olur.</summary>
    public static string? BuildNumber(char?[] digits)
    {
        var first = Array.FindIndex(digits, d => d is not null);
        if (first < 0) return null;
        var last = Array.FindLastIndex(digits, d => d is not null);
        return new string(digits[first..(last + 1)].Select(d => d ?? '?').ToArray());
    }
}

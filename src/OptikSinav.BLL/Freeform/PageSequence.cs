namespace OptikSinav.BLL.Freeform;

/// <param name="Items">Kâğıdı oluşturan fotoğrafların toplu seçimdeki sırası (0'dan).</param>
/// <param name="Error">Kâğıt eksikse nedeni; bu kâğıt okunmaz.</param>
public sealed record PageGroup(IReadOnlyList<int> Items, string? Error);

/// <summary>
/// Kamerayla kaydedilmiş (karekodsuz) çok sayfalı sınavda toplu seçilen fotoğrafları kâğıtlara ayırır. Fotoğrafın kaçıncı
/// sayfa olduğu bilinir ama kimin olduğu bilinmez; bu yüzden sayfalar kâğıt kâğıt ve 1'den başlayarak gelmelidir. Sırayı bozan
/// kâğıt okunmaz: bir öğrencinin cevapları başkasına yazılmasındansa kullanıcıya sorulur.
/// </summary>
public static class PageSequence
{
    /// <param name="pages">Sırayla her fotoğrafın sayfa numarası (1'den); tanınmayan fotoğraf 0.</param>
    /// <param name="reversed">Kâğıtlar tarayıcıdan ters sırada çıkmış (son sayfa önde).</param>
    public static IReadOnlyList<PageGroup> Arrange(IReadOnlyList<int> pages, int pageCount, bool reversed = false)
    {
        var groups = new List<List<int>>();
        List<int>? open = null;
        foreach (var i in reversed ? Enumerable.Range(0, pages.Count).Reverse() : Enumerable.Range(0, pages.Count))
        {
            // Tanınmayan fotoğraf sıradaki sayfanın yerini tutar; ardından gelen sayfa böylece başka kâğıda kaymaz.
            var follows = open is not null && open.Count < pageCount && (pages[i] == open.Count + 1 || pages[i] == 0);
            if (!follows) groups.Add(open = []);
            open!.Add(i);
        }
        var result = groups.Select(g => new PageGroup(g, Problem(g))).ToList();
        if (reversed) result.Reverse();
        return result;

        string? Problem(List<int> group)
        {
            if (group.Any(i => pages[i] == 0))
                return "Fotoğraf kayıtlı soru kâğıdıyla eşleşmedi. Kâğıdın tamamı görünecek şekilde yeniden çekin.";
            var missing = Enumerable.Range(1, pageCount).Except(group.Select(i => pages[i])).ToList();
            return missing.Count == 0 ? null
                : $"Eksik sayfa: {string.Join(", ", missing)}. Fotoğraflar kâğıt kâğıt ve sayfa sırasıyla gelmeli; bu kâğıdı tek tek okutun.";
        }
    }

    /// <summary>Düz sırada olmuyor ama ters çevrilince bütün kâğıtlar tamam: tarayıcı sayfaları ters vermiş olabilir.</summary>
    public static bool LooksReversed(IReadOnlyList<int> pages, int pageCount) =>
        pageCount > 1 && Arrange(pages, pageCount).Any(g => g.Error is not null) && Arrange(pages, pageCount, reversed: true).All(g => g.Error is null);
}

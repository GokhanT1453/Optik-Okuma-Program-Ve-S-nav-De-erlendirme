using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace OptikSinav.Client;

/// <summary>Sunucunun dağıttığı Android uygulaması. Sunucudaki surum.json dosyasının içeriğiyle aynıdır.</summary>
/// <param name="Code">Android sürüm kodu (ApplicationVersion); her yeni sürümde büyür. Güncelleme olup olmadığı buna bakılarak anlaşılır.</param>
/// <param name="Version">Ekranda gösterilen sürüm ("1.8").</param>
/// <param name="Sha256">Dosyanın özeti (64 onaltılık hane); eksik veya bozuk inen dosya kurulmaz.</param>
/// <param name="Notes">Kısa "yenilikler" satırları.</param>
public sealed record AndroidRelease(int Code, string Version, long Size, string Sha256, IReadOnlyList<string>? Notes = null)
{
    [JsonIgnore]
    public bool IsValid => Code > 0 && Size > 0 && !string.IsNullOrWhiteSpace(Version) && Sha256 is { Length: 64 } && Sha256.All(char.IsAsciiHexDigit);
}

/// <summary>
/// Uygulamanın yeni sürümünü (yaklaşık 50 MB) telefona indirir. Mobil internette bağlantı kopabilir: indirme kaldığı yerden
/// sürer, yarım kalan dosya sonraki denemede de kullanılır. Dosya ancak özeti tutuyorsa verilir.
/// </summary>
/// <param name="folder">Yalnızca güncelleme dosyalarının durduğu klasör; eski sürümlerin dosyaları silinir.</param>
public sealed class AndroidUpdateDownload(OptikSinavApiClient api, string folder)
{
    private const int MaxFailures = 4; // hiç ilerlemeden art arda

    /// <summary>Bu süre boyunca hiç veri gelmezse bağlantı kopmuş sayılır.</summary>
    public TimeSpan StallLimit { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <param name="progress">O ana kadar inen bayt sayısı.</param>
    /// <returns>İnen dosyanın yolu.</returns>
    /// <exception cref="HttpRequestException">Bağlantı kurulamıyor.</exception>
    /// <exception cref="ApiException">Sunucu dosyayı vermiyor, dosya bozuk veya telefona yazılamıyor.</exception>
    public async Task<string> RunAsync(AndroidRelease release, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        if (!release.IsValid) throw new ApiException("Sunucudaki güncelleme bilgisi okunamadı.");

        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"OptikSinav-{release.Code}-{release.Sha256[..8]}.apk");
        var part = file + ".part";
        foreach (var old in Directory.GetFiles(folder).Where(f => f != file && f != part)) File.Delete(old);
        if (await IsIntactAsync(file, release, ct)) return file; // daha önce inmiş, kurulumdan vazgeçilmiş

        for (var failures = 0; LengthOf(part) != release.Size;)
        {
            var before = LengthOf(part);
            try
            {
                await AppendAsync(release, part, progress, ct);
            }
            catch (Exception ex) when (ex is not ApiException)
            {
                ct.ThrowIfCancellationRequested();
                failures = LengthOf(part) > before ? 1 : failures + 1;
                if (failures >= MaxFailures) throw new HttpRequestException("İndirme yarıda kaldı.", ex);
                await Task.Delay(RetryDelay, ct);
            }
        }

        if (!await IsIntactAsync(part, release, ct))
        {
            File.Delete(part);
            throw new ApiException("İndirilen dosya bozuk çıktı. Yeniden deneyin.");
        }
        File.Move(part, file, overwrite: true);
        return file;
    }

    /// <summary>Dosyanın kalanını ister ve sonuna ekler.</summary>
    private async Task AppendAsync(AndroidRelease release, string part, IProgress<long>? progress, CancellationToken ct)
    {
        var done = LengthOf(part);
        if (done > release.Size) { File.Delete(part); done = 0; }

        var response = await api.OpenAndroidAppAsync(done, release.Sha256, ct);
        try
        {
            if (response.StatusCode == HttpStatusCode.OK) done = 0; // sunucu baştan gönderiyor
            else if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != done)
            {
                File.Delete(part);
                throw new ApiException("Sunucu güncelleme dosyasını vermedi. Biraz sonra yeniden deneyin.", response.StatusCode);
            }

            var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = new FileStream(part, done == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write);
            var buffer = new byte[128 * 1024];
            while (done < release.Size)
            {
                // Android'in bağlantı akışı iptali dinlemeyebilir; bu yüzden okumanın kendisi değil, beklemesi sınırlanır.
                var read = await input.ReadAsync(buffer, ct).AsTask().WaitAsync(StallLimit, ct);
                if (read == 0) throw new IOException("Bağlantı erken kapandı.");
                if ((done += read) > release.Size) throw new ApiException("Sunucudaki dosya değişti. Yeniden deneyin.");
                try { await output.WriteAsync(buffer.AsMemory(0, read), ct); }
                catch (IOException) { throw new ApiException("Dosya telefona yazılamadı. Telefonda yer kalmamış olabilir."); }
                progress?.Report(done);
            }
        }
        finally
        {
            _ = Task.Run(() => { try { response.Dispose(); } catch (Exception) { } }); // kopmuş bağlantının kapanması beklenmez
        }
    }

    private static long LengthOf(string file) => new FileInfo(file) is { Exists: true } info ? info.Length : 0;

    private static async Task<bool> IsIntactAsync(string file, AndroidRelease release, CancellationToken ct)
    {
        if (LengthOf(file) != release.Size) return false;
        await using var stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}

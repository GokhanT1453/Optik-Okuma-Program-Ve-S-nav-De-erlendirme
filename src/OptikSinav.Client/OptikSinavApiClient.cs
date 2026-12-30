using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace OptikSinav.Client;

/// <summary>Token'ın kalıcı saklanması (mobilde SecureStorage).</summary>
public interface ITokenStore
{
    Task<TokenResponse?> LoadAsync();
    Task SaveAsync(TokenResponse? token);
}

public sealed class InMemoryTokenStore : ITokenStore
{
    private TokenResponse? _token;
    public Task<TokenResponse?> LoadAsync() => Task.FromResult(_token);
    public Task SaveAsync(TokenResponse? token) { _token = token; return Task.CompletedTask; }
}

public class ApiException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;
}

/// <summary>
/// Optik Sınav sunucu API istemcisi. Erişim token'ı süresi dolunca (401) yenileme token'ıyla bir kez yenilenir
/// ve istek tekrarlanır; yenileme de başarısızsa kullanıcıdan yeniden giriş istenir.
/// </summary>
public sealed class OptikSinavApiClient(HttpClient http, ITokenStore tokenStore)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private TokenResponse? _token;

    public HttpClient Http => http;
    public bool IsAuthenticated => _token is not null;

    // ------------------------------------------------------------------ Oturum

    public async Task LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/login", new LoginRequest(userName, password), Json, ct);
        if (!response.IsSuccessStatusCode)
            throw new ApiException(await ReadErrorAsync(response, "Giriş başarısız."), response.StatusCode);

        _token = await ReadAsync<TokenResponse>(response, ct);
        await tokenStore.SaveAsync(_token);
    }

    /// <summary>Kayıtlı token ile oturumu geri yükler; geçerli değilse false.</summary>
    public async Task<bool> TryRestoreAsync(CancellationToken ct = default)
    {
        _token = await tokenStore.LoadAsync();
        if (_token is null) return false;
        try
        {
            await GetMeAsync(ct);
            return true;
        }
        catch (ApiException ex) when (ex.IsUnauthorized)
        {
            await LogoutAsync();
            return false;
        }
    }

    public async Task LogoutAsync()
    {
        _token = null;
        await tokenStore.SaveAsync(null);
    }

    public Task<MeResponse> GetMeAsync(CancellationToken ct = default) => GetAsync<MeResponse>("api/me", ct);

    /// <summary>
    /// Aynı kullanıcı için site oturumu açar; dönen "Set-Cookie" değerleri uygulamanın gömülü tarayıcısına verilir.
    /// Böylece panel, rapor gibi site sayfaları yeniden giriş istemeden açılır.
    /// </summary>
    public async Task<IReadOnlyList<string>> OpenWebSessionAsync(CancellationToken ct = default)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "api/auth/web-session"), ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new ApiException("Bu bölüm için bilgisayardaki programın 0.9 veya daha yeni sürümü gerekir.", response.StatusCode);
        if (!response.IsSuccessStatusCode)
            throw new ApiException(await ReadErrorAsync(response, "Sayfa oturumu açılamadı."), response.StatusCode);
        return response.Headers.TryGetValues("Set-Cookie", out var cookies) ? [.. cookies] : [];
    }

    // ------------------------------------------------------------------ Uygulamanın kendini güncellemesi

    /// <summary>İşaretli isteğin yanıtı belleğe alınmaz, geldikçe okunur (bkz. mobil uygulamadaki ConnectionErrorHandler).</summary>
    public static readonly HttpRequestOptionsKey<bool> Streamed = new("OptikSinav.Streamed");

    /// <summary>Sunucunun dağıttığı uygulama sürümü. Sunucu dağıtmıyorsa (0.14 öncesi sürümler dahil) null.</summary>
    public async Task<AndroidRelease?> GetAndroidReleaseAsync(CancellationToken ct = default)
    {
        try { return await GetAsync<AndroidRelease>("api/app/android", ct) is { IsValid: true } release ? release : null; }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    /// <summary>Uygulama dosyasının <paramref name="from"/> baytından sonrasını açar; sunucudaki dosya bu özette değilse baştan gelir.</summary>
    internal Task<HttpResponseMessage> OpenAndroidAppAsync(long from, string sha256, CancellationToken ct) => SendAsync(() =>
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/app/android/apk");
        request.Options.Set(Streamed, true);
        if (from > 0)
        {
            request.Headers.Range = new RangeHeaderValue(from, null);
            request.Headers.IfRange = new RangeConditionHeaderValue($"\"{sha256}\"");
        }
        return request;
    }, ct, HttpCompletionOption.ResponseHeadersRead);

    // ------------------------------------------------------------------ Sınavlar

    /// <param name="includeDrafts">Tanımı henüz tamamlanmamış (taslak) sınavlar da gelsin.</param>
    public Task<List<ExamSummary>> GetExamsAsync(CancellationToken ct = default, bool includeDrafts = false) =>
        GetAsync<List<ExamSummary>>(includeDrafts ? "api/exams?drafts=true" : "api/exams", ct);

    public Task<ExamDetail> GetExamAsync(int examId, CancellationToken ct = default) => GetAsync<ExamDetail>($"api/exams/{examId}", ct);

    /// <param name="imageIds">Serbest kâğıtta okuma sırasında sunucuya kaydedilmiş sayfa görüntüleri (jpeg yerine).</param>
    /// <param name="booklet">Birden çok kitapçıklı sınavda anahtarın ait olduğu tür ("A").</param>
    public Task<OperationResponse> SubmitAnswerKeyAsync(int examId, string answers, double? confidence, byte[]? jpeg,
        CancellationToken ct = default, string? imageIds = null, string? booklet = null) =>
        PostOperationAsync($"api/exams/{examId}/answer-key", () => BuildForm(answers, null, null, confidence, jpeg, imageIds, booklet), ct);

    public Task<OperationResponse> ApproveAnswerKeyAsync(int examId, CancellationToken ct = default) =>
        PostOperationAsync($"api/exams/{examId}/answer-key/approve", () => null, ct);

    public Task<OperationResponse> SubmitPaperAsync(int examId, string? studentNumber, string? studentName, string answers,
        double? confidence, byte[]? jpeg, CancellationToken ct = default, string? imageIds = null, string? booklet = null) =>
        PostOperationAsync($"api/exams/{examId}/papers", () => BuildForm(answers, studentNumber, studentName, confidence, jpeg, imageIds, booklet), ct);

    /// <summary>Serbest kâğıt: öğretmen kopyasının boş sayfalarını okuma referansı olarak gönderir.</summary>
    public Task<OperationResponse> SubmitBlankPagesAsync(int examId, IReadOnlyList<byte[]> pages, CancellationToken ct = default) =>
        PostOperationAsync($"api/exams/{examId}/freeform/blank", () => BuildPages(pages), ct);

    /// <summary>
    /// Sunucuda okuma: serbest kâğıtta bir öğrencinin (veya cevap anahtarının) tüm sayfaları, kayıtlı optik şablonunda
    /// tek fotoğraf gönderilir. Kayıt yapmaz; dönen sonuç kontrol edilip <see cref="SubmitPaperAsync"/> /
    /// <see cref="SubmitAnswerKeyAsync"/> ile imageIds verilerek kaydedilir.
    /// </summary>
    public async Task<FreeformReadResponse> ReadOnServerAsync(int examId, bool isAnswerKey, IReadOnlyList<byte[]> pages, CancellationToken ct = default)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post,
            $"api/exams/{examId}/read?mode={(isAnswerKey ? "key" : "paper")}") { Content = BuildPages(pages) }, ct);
        if (!response.IsSuccessStatusCode)
            throw new ApiException(await ReadErrorAsync(response, "Kâğıt okunamadı."), response.StatusCode);
        return await ReadAsync<FreeformReadResponse>(response, ct);
    }

    public Task<OperationResponse> FinishReadingAsync(int examId, CancellationToken ct = default) =>
        PostOperationAsync($"api/exams/{examId}/finish-reading", () => null, ct);

    // ------------------------------------------------------------------ Altyapı

    private static MultipartFormDataContent BuildPages(IReadOnlyList<byte[]> pages)
    {
        var form = new MultipartFormDataContent();
        for (var i = 0; i < pages.Count; i++)
        {
            var image = new ByteArrayContent(pages[i]);
            image.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(image, "images", $"sayfa{i + 1}.jpg");
        }
        return form;
    }

    private static MultipartFormDataContent BuildForm(string answers, string? number, string? name, double? confidence, byte[]? jpeg,
        string? imageIds = null, string? booklet = null)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(answers), "Answers" }
        };
        if (booklet is not null) form.Add(new StringContent(booklet), "Booklet");
        if (imageIds is not null) form.Add(new StringContent(imageIds), "ImageIds");
        if (number is not null) form.Add(new StringContent(number), "StudentNumber");
        if (name is not null) form.Add(new StringContent(name), "StudentName");
        if (confidence is not null)
            form.Add(new StringContent(confidence.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), "Confidence");
        if (jpeg is not null)
        {
            var image = new ByteArrayContent(jpeg);
            image.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(image, "Image", "kagit.jpg");
        }
        return form;
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
        if (!response.IsSuccessStatusCode)
            throw new ApiException(await ReadErrorAsync(response, "İstek başarısız."), response.StatusCode);
        return await ReadAsync<T>(response, ct);
    }

    /// <summary>
    /// Başarılı yanıtın gövdesi. Yerine bir web sayfası da gelebilir: 0.14.1 öncesi sunucu tanımadığı adresi giriş sayfasına yönlendirir,
    /// ortak Wi-Fi'ler araya kendi giriş sayfasını koyar. Bu durumda bölüm sunucuda yok sayılır (NotFound).
    /// </summary>
    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            if (await response.Content.ReadFromJsonAsync<T>(Json, ct) is { } body) return body;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }
        throw new ApiException("Sunucudan beklenmeyen bir yanıt geldi. Bilgisayardaki programın güncel olduğunu ve telefonun internetini kontrol edin.", HttpStatusCode.NotFound);
    }

    /// <summary>İş akışı yanıtları 200 (başarı/uyarı), 400 (doğrulama) ve 409 (kural ihlali) ile aynı gövdeyi taşır.</summary>
    private async Task<OperationResponse> PostOperationAsync(string url, Func<HttpContent?> content, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, url) { Content = content() }, ct);
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
        {
            var body = await TryReadAsync<OperationResponse>(response, ct);
            if (body is not null) return body;
        }
        throw new ApiException(await ReadErrorAsync(response, "İşlem başarısız."), response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> factory, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var response = await SendWithTokenAsync(factory(), completion, ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized || _token is null) return response;

        response.Dispose();
        if (!await RefreshAsync(ct))
            throw new ApiException("Oturum süresi doldu. Lütfen tekrar giriş yapın.", HttpStatusCode.Unauthorized);
        return await SendWithTokenAsync(factory(), completion, ct);
    }

    private Task<HttpResponseMessage> SendWithTokenAsync(HttpRequestMessage request, HttpCompletionOption completion, CancellationToken ct)
    {
        if (_token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token.AccessToken);
        return http.SendAsync(request, completion, ct);
    }

    private async Task<bool> RefreshAsync(CancellationToken ct)
    {
        await _refreshLock.WaitAsync(ct);
        try
        {
            if (_token is null) return false;
            using var response = await http.PostAsJsonAsync("api/auth/refresh", new RefreshRequest(_token.RefreshToken), Json, ct);
            if (!response.IsSuccessStatusCode)
            {
                await LogoutAsync();
                return false;
            }
            _token = await ReadAsync<TokenResponse>(response, ct);
            await tokenStore.SaveAsync(_token);
            return true;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static async Task<T?> TryReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        try { return await response.Content.ReadFromJsonAsync<T>(Json, ct); }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, string fallback)
    {
        var body = await TryReadAsync<OperationResponse>(response, CancellationToken.None);
        if (!string.IsNullOrWhiteSpace(body?.Message)) return body.Message;
        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Oturum geçersiz. Lütfen tekrar giriş yapın.",
            HttpStatusCode.Forbidden => "Bu işlem için yetkiniz yok.",
            HttpStatusCode.NotFound => "Kayıt bulunamadı veya erişim yetkiniz yok.",
            HttpStatusCode.TooManyRequests => "Çok fazla deneme yapıldı. Bir dakika sonra tekrar deneyin.",
            _ => $"{fallback} (HTTP {(int)response.StatusCode})"
        };
    }
}

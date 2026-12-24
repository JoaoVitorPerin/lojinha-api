using System.Net.Http.Headers;

namespace Lojinha.Api.Services;

/// <summary>Acesso ao bucket de imagens de produtos no Supabase Storage.</summary>
public sealed class ProductImageStorage
{
    private const string Bucket = "product-images";
    private readonly HttpClient _http;
    private readonly string _publicBaseUrl;

    public ProductImageStorage(HttpClient http, IConfiguration configuration)
    {
        var url = Required(configuration, "Supabase:Url").TrimEnd('/');
        var secretKey = Required(configuration, "Supabase:SecretKey");

        _http = http;
        _http.BaseAddress = new Uri($"{url}/storage/v1/");
        _http.DefaultRequestHeaders.Add("apikey", secretKey);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secretKey);
        _publicBaseUrl = $"{url}/storage/v1/object/public/{Bucket}";
    }

    public static string Required(IConfiguration configuration, string key)
    {
        return configuration[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException(
                $"Missing configuration: {key}. Configure it using .NET user-secrets or {key.Replace(":", "__")}.");
    }

    public string PublicUrl(string path) => $"{_publicBaseUrl}/{path}";

    /// <summary>Indica se o endereço é de um arquivo deste bucket.</summary>
    public bool IsPublicUrl(string url) =>
        url.StartsWith($"{_publicBaseUrl}/", StringComparison.OrdinalIgnoreCase);

    public async Task UploadAsync(string path, byte[] webp, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"object/{Bucket}/{path}")
        {
            Content = new ByteArrayContent(webp)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/webp");
        // O nome do arquivo nunca é reaproveitado, então o navegador pode guardar por um ano.
        request.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromDays(365) };
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>Apaga os arquivos; os que já não existem são ignorados pelo Storage.</summary>
    public async Task DeleteAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"object/{Bucket}")
        {
            Content = JsonContent.Create(new { prefixes = paths })
        };
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"Supabase Storage respondeu {(int)response.StatusCode}: {body}",
                inner: null,
                response.StatusCode);
        }
    }
}

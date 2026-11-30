using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;

namespace Orchestration;

internal enum Phase { Identity, Content, Lifecycle, Calendar }

internal sealed record DestinationRequest(
    Phase Phase, PmsSnapshot Source, ExternalMapping[] Mappings, PublicationIntent? Intent = null,
    bool CanCreate = false, Guid? CreateKey = null, string? RootCode = null);

internal sealed record DestinationResult(
    bool Verified, ExternalMapping[] Mappings, string? RootCode, Evidence[] Evidence);

internal sealed record Evidence(
    string Phase, string Outcome, string? Step = null, CalendarDimension? Dimension = null,
    int? HttpStatus = null, object? Detail = null)
{
    public DateTimeOffset AtUtc { get; init; } = DateTimeOffset.UtcNow;
}

internal sealed record Reply(HttpStatusCode? Status, JsonElement? Body = null, string? Error = null)
{
    public string WriteOutcome => (int?)Status switch
    {
        >= 200 and < 300 => "acknowledged",
        >= 400 and < 500 when Status != HttpStatusCode.RequestTimeout => "rejected",
        _ => "unknown"
    };
}

internal sealed class JsonHttp(HttpClient client)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static RemoteRequest Request<T>(string method, string path, T payload) =>
        new(method, path, JsonSerializer.SerializeToElement(payload, Json));

    public static HttpClient CreateClient(string? origin, int timeoutSeconds)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.UserInfo.Length != 0 || timeoutSeconds is < 1 or > 86400)
            throw new ArgumentException("Configurá un origen HTTP(S) y un timeout de 1 a 86400 segundos.");
        return new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
        {
            BaseAddress = uri,
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };
    }

    public async Task<Reply> SendAsync(RemoteRequest request, CancellationToken token, bool readBody = true,
        Guid? idempotencyKey = null)
    {
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Path);
        if (request.Body is { } body)
            message.Content = new StringContent(body.GetRawText(), Encoding.UTF8, "application/json");
        if (idempotencyKey is { } key)
            message.Headers.Add("Idempotency-Key", key.ToString("D"));

        HttpStatusCode? status = null;
        try
        {
            using var response = await client.SendAsync(message, token);
            status = response.StatusCode;
            if (!readBody || response.Content.Headers.ContentLength == 0 || status == HttpStatusCode.NoContent)
                return new(status);
            return new(status, await response.Content.ReadFromJsonAsync<JsonElement>(Json, token));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(status, Error: "timeout");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or NotSupportedException)
        {
            return new(status, Error: error.Message);
        }
    }
}

using System.Globalization;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using Npgsql;
using Orchestration;
using RabbitMQ.Client.Exceptions;

var builder = WebApplication.CreateBuilder(args);
var section = builder.Configuration.GetRequiredSection("Orchestration");
var settings = section.Get<Settings>() ?? new();
if (!DateOnly.TryParseExact(settings.From, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
    !DateOnly.TryParseExact(settings.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) ||
    settings.OtaAChannelId <= 0 || settings.OtaBChannelId <= 0 || settings.OtaAChannelId == settings.OtaBChannelId ||
    settings.Sample.Length == 0 || settings.Sample.Any(string.IsNullOrWhiteSpace) ||
    settings.Sample.Distinct(StringComparer.Ordinal).Count() != settings.Sample.Length ||
    string.IsNullOrWhiteSpace(settings.JournalPath))
    throw new ArgumentException("Configurá la ventana YYYY-MM-DD, los canales, la muestra y el JSONL de E2.");
var window = new DateWindow(from, until);
var connection = builder.Configuration.GetConnectionString("PmsDb");
if (string.IsNullOrWhiteSpace(connection))
    throw new ArgumentException("Configurá ConnectionStrings:PmsDb.");

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
builder.Services.AddSingleton<PmsReader>();
builder.Services.AddSingleton(_ => new Journal(settings.JournalPath));
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<RequestQueue>();
builder.Services.AddHostedService<RequestConsumer>();
builder.Services.AddKeyedSingleton<HttpClient>("pms", (_, _) => JsonHttp.CreateClient(settings.PmsBaseUrl, settings.PmsTimeoutSeconds));
builder.Services.AddKeyedSingleton<HttpClient>("ota-a", (_, _) => JsonHttp.CreateClient(settings.OtaAServiceUrl, settings.ServiceTimeoutSeconds));
builder.Services.AddKeyedSingleton<HttpClient>("ota-b", (_, _) => JsonHttp.CreateClient(settings.OtaBServiceUrl, settings.ServiceTimeoutSeconds));
builder.Services.AddSingleton(services => new Coordinator(settings, window, services.GetRequiredService<PmsReader>(),
    services.GetRequiredService<Journal>(), new(services.GetRequiredKeyedService<HttpClient>("pms")),
    new(services.GetRequiredKeyedService<HttpClient>("ota-a")), new(services.GetRequiredKeyedService<HttpClient>("ota-b"))));

var app = builder.Build();
_ = app.Services.GetRequiredService<Coordinator>();
app.MapGet("/health", () => Results.Ok());
app.MapPost("/synchronizations", async (SyncRequest request, RequestQueue queue, CancellationToken token) =>
{
    var properties = request.PropertyIds ?? settings.Sample;
    if (!settings.ValidSample(properties) || request.RequestId == Guid.Empty)
        return Results.BadRequest(new { error = "Indicá IDs únicos de la muestra y un requestId válido, o usá la muestra completa." });
    return await EnqueueAsync(new(request.RequestId ?? Guid.NewGuid(), properties), queue, token);
});
app.MapPost("/synchronizations/recover", async (SyncRequest? request, Journal journal, RequestQueue queue, CancellationToken token) =>
{
    var pending = journal.Pending().Select(item => item.Key).Where(property =>
        settings.Sample.Contains(property, StringComparer.Ordinal)).ToArray();
    var properties = request?.PropertyIds ?? pending;
    if (request?.RequestId == Guid.Empty || (request?.PropertyIds is not null && !settings.ValidSample(properties)))
        return Results.BadRequest(new { error = "Indicá IDs únicos de la muestra y un requestId nuevo, o recuperá todo lo pendiente." });
    return properties.Length == 0 ? Results.NoContent() :
        await EnqueueAsync(new(request?.RequestId ?? Guid.NewGuid(), properties), queue, token);
});
await app.RunAsync();

static async Task<IResult> EnqueueAsync(Activation activation, RequestQueue queue, CancellationToken token)
{
    try
    {
        await queue.PublishAsync(activation, token);
        return Results.Accepted(value: new { activation.RequestId, activation.PropertyIds });
    }
    catch (Exception error) when (error is RabbitMQClientException or TimeoutException)
    {
        return Results.Json(new { activation.RequestId, status = "unconfirmed" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}

internal sealed record SyncRequest(Guid? RequestId = null, string[]? PropertyIds = null);

internal sealed class Settings
{
    public string From { get; set; } = "";
    public string Until { get; set; } = "";
    public long OtaAChannelId { get; set; }
    public long OtaBChannelId { get; set; }
    public string[] Sample { get; set; } = [];
    public string JournalPath { get; set; } = "";
    public string PmsBaseUrl { get; set; } = "";
    public string OtaAServiceUrl { get; set; } = "";
    public string OtaBServiceUrl { get; set; } = "";
    public int PmsTimeoutSeconds { get; set; } = 10;
    public int ServiceTimeoutSeconds { get; set; } = 180;

    public bool ValidSample(string[] properties) => properties.Length > 0 &&
        properties.Distinct(StringComparer.Ordinal).Count() == properties.Length &&
        properties.All(property => Sample.Contains(property, StringComparer.Ordinal));
}

using System.Globalization;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using Npgsql;
using Orchestration;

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
builder.Services.AddKeyedSingleton<HttpClient>("pms", (_, _) => JsonHttp.CreateClient(settings.PmsBaseUrl, settings.PmsTimeoutSeconds));
builder.Services.AddKeyedSingleton<HttpClient>("ota-a", (_, _) => JsonHttp.CreateClient(settings.OtaAServiceUrl, settings.ServiceTimeoutSeconds));
builder.Services.AddKeyedSingleton<HttpClient>("ota-b", (_, _) => JsonHttp.CreateClient(settings.OtaBServiceUrl, settings.ServiceTimeoutSeconds));
builder.Services.AddSingleton(services => new Coordinator(settings, window, services.GetRequiredService<PmsReader>(),
    services.GetRequiredService<Journal>(), new(services.GetRequiredKeyedService<HttpClient>("pms")),
    new(services.GetRequiredKeyedService<HttpClient>("ota-a")), new(services.GetRequiredKeyedService<HttpClient>("ota-b"))));

var app = builder.Build();
_ = app.Services.GetRequiredService<Coordinator>();
app.MapGet("/health", () => Results.Ok());
app.MapPost("/synchronizations", async (SyncRequest request, Coordinator coordinator, CancellationToken token) =>
{
    var properties = request.PropertyIds ?? settings.Sample;
    if (properties.Length == 0 || properties.Distinct(StringComparer.Ordinal).Count() != properties.Length ||
        properties.Any(property => !settings.Sample.Contains(property, StringComparer.Ordinal)) || request.RequestId == Guid.Empty)
        return Results.BadRequest(new { error = "Indicá IDs únicos de la muestra y un requestId válido, o usá la muestra completa." });
    var result = await coordinator.SyncAsync(new(request.RequestId ?? Guid.NewGuid(), properties), token);
    return Respond(result);
});
app.MapPost("/synchronizations/recover", async (Coordinator coordinator, CancellationToken token) =>
    Respond(await coordinator.SyncAsync(null, token)));
app.Run();

static IResult Respond(PropertyResult[] results) =>
    Results.Json(results, statusCode: results.All(result => result.Verified) ? StatusCodes.Status200OK : StatusCodes.Status202Accepted);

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
}

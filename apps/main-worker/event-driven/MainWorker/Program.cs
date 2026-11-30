using System.Globalization;
using Events;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var settings = builder.Configuration.GetRequiredSection("Events").Get<Settings>() ?? new();
if (!DateOnly.TryParseExact(settings.From, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
    !DateOnly.TryParseExact(settings.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) ||
    settings.OtaAChannelId <= 0 || settings.OtaBChannelId <= 0 || settings.OtaAChannelId == settings.OtaBChannelId ||
    settings.Sample.Length == 0 || settings.Sample.Any(string.IsNullOrWhiteSpace) ||
    settings.Sample.Distinct(StringComparer.Ordinal).Count() != settings.Sample.Length ||
    string.IsNullOrWhiteSpace(settings.JournalPath))
    throw new ArgumentException("Configurá la ventana YYYY-MM-DD, los canales, la muestra y el JSONL de E3.");
var window = new DateWindow(from, until);
var connection = builder.Configuration.GetConnectionString("PmsDb");
if (string.IsNullOrWhiteSpace(connection))
    throw new ArgumentException("Configurá ConnectionStrings:PmsDb.");

builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(window);
builder.Services.AddSingleton<Broker>();
builder.Services.AddSingleton(_ => new DispatchStore(settings.JournalPath));
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
builder.Services.AddSingleton<PmsReader>();
builder.Services.AddHostedService<Publisher>();

var app = builder.Build();
app.MapGet("/health", () => Results.Ok());
app.MapPost("/synchronizations", IResult (SyncRequest request, DispatchStore store) =>
{
    var properties = request.PropertyIds ?? settings.Sample;
    if (properties.Length == 0 || properties.Distinct(StringComparer.Ordinal).Count() != properties.Length ||
        properties.Any(property => !settings.Sample.Contains(property, StringComparer.Ordinal)) || request.RequestId == Guid.Empty)
        return Results.BadRequest(new { error = "Indicá IDs únicos de la muestra y un requestId válido, o usá la muestra completa." });
    var cycle = request.RequestId ?? Guid.NewGuid();
    var result = store.Accept(cycle, properties);
    if (result == Acceptance.Conflict)
        return Results.Conflict(new { error = "El requestId ya se usó con otro conjunto de alojamientos." });
    return Results.Accepted(value: new { requestId = cycle, propertyIds = properties, duplicate = result == Acceptance.Duplicate });
});
await app.RunAsync();

internal sealed record SyncRequest(Guid? RequestId = null, string[]? PropertyIds = null);

internal sealed class Settings
{
    public string From { get; set; } = "";
    public string Until { get; set; } = "";
    public long OtaAChannelId { get; set; }
    public long OtaBChannelId { get; set; }
    public string[] Sample { get; set; } = [];
    public string JournalPath { get; set; } = "";
}

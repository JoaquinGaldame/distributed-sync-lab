using System.Globalization;
using IntegrationsCore.Contracts;
using IntegrationsCore.OtaA;
using IntegrationsCore.OtaB;
using Microsoft.Extensions.Configuration;

namespace Batch;

internal sealed class BatchSettings
{
    public bool RunOnce { get; set; }
    public int IntervalSeconds { get; set; } = 30;
    public int HttpTimeoutSeconds { get; set; } = 10;
    public string From { get; set; } = "";
    public string Until { get; set; } = "";
    public long OtaAChannelId { get; set; }
    public long OtaBChannelId { get; set; }
    public string PmsBaseUrl { get; set; } = "";
    public string OtaABaseUrl { get; set; } = "";
    public string OtaBBaseUrl { get; set; } = "";
    public string JournalPath { get; set; } = "";
    public string[] Sample { get; set; } = [];
    public ScenarioProfile Scenario { get; set; } = null!;
    public OtaAProfile OtaAProfile { get; set; } = null!;
    public OtaBProfile OtaBProfile { get; set; } = null!;

    public DateWindow Window { get; private set; } = null!;
    public Uri OtaAEndpoint { get; private set; } = null!;
    public Uri OtaBEndpoint { get; private set; } = null!;
    public Uri PmsEndpoint { get; private set; } = null!;
    public TimeSpan Interval => TimeSpan.FromSeconds(IntervalSeconds);
    public TimeSpan HttpTimeout => TimeSpan.FromSeconds(HttpTimeoutSeconds);

    public static BatchSettings Load(IConfiguration configuration)
    {
        var settings = configuration.GetRequiredSection("Batch").Get<BatchSettings>() ?? new();
        if (settings.IntervalSeconds <= 0 || settings.Interval.TotalMilliseconds > uint.MaxValue - 1 ||
            settings.HttpTimeoutSeconds <= 0 || settings.HttpTimeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentException("Configurá IntervalSeconds y HttpTimeoutSeconds con duraciones positivas admitidas por .NET.");
        if (!DateOnly.TryParseExact(settings.From, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
            !DateOnly.TryParseExact(settings.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until))
            throw new ArgumentException("Configurá Batch:From y Batch:Until con fechas YYYY-MM-DD.");
        settings.Window = new(from, until);

        if (settings.OtaAChannelId <= 0 || settings.OtaBChannelId <= 0 ||
            settings.OtaAChannelId == settings.OtaBChannelId)
            throw new ArgumentException("Configurá IDs distintos y positivos para ambos canales PMS.");
        if (settings.Scenario is null || settings.OtaAProfile is null || settings.OtaBProfile is null ||
            !settings.OtaAProfile.CurrencyIds.TryGetValue("ARS", out var ars) || ars <= 0 ||
            !settings.OtaBProfile.CurrencyDecimals.TryGetValue("ARS", out var decimals) || decimals != 2)
            throw new ArgumentException("Configurá Scenario, OtaAProfile y OtaBProfile con el catálogo efectivo de ARS de cada OTA.");
        settings.PmsEndpoint = Endpoint(settings.PmsBaseUrl, nameof(PmsBaseUrl));
        settings.OtaAEndpoint = Endpoint(settings.OtaABaseUrl, nameof(OtaABaseUrl));
        settings.OtaBEndpoint = Endpoint(settings.OtaBBaseUrl, nameof(OtaBBaseUrl));
        if (string.IsNullOrWhiteSpace(settings.JournalPath))
            throw new ArgumentException("Configurá Batch:JournalPath.");
        if (settings.Sample.Length == 0 || settings.Sample.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Configurá al menos un identificador PMS en Batch:Sample.");
        if (settings.Sample.Distinct(StringComparer.Ordinal).Count() != settings.Sample.Length)
            throw new ArgumentException("Cada alojamiento debe figurar una sola vez en Batch:Sample.");

        return settings;
    }

    private static Uri Endpoint(string value, string name)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new ArgumentException($"Configurá Batch:{name} con el origen HTTP(S) del simulador.");
        return uri;
    }
}

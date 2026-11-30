using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExperimentRunner;

internal sealed record Scenario(string Name, DateOnly From, DateOnly Until, string Seed, int SampleSize,
    string Workload, string PmsDump, string OtaADump, string OtaBDump, string Dataset,
    JsonElement Profile, JsonElement OtaAProfile, JsonElement OtaBProfile,
    int DurationSeconds = 600, int PollSeconds = 2, int BatchIntervalSeconds = 10, int SetupSeconds = 300,
    string Pace = "sequential", Fault[]? Faults = null)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public void Validate(Step[] steps)
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Seed) || string.IsNullOrWhiteSpace(Dataset) ||
            SampleSize < 1 || Until.DayNumber - From.DayNumber is < 1 or > 730 ||
            SetupSeconds < 1 || DurationSeconds < 1 || PollSeconds < 1 || BatchIntervalSeconds < 1 ||
            new[] { Profile, OtaAProfile, OtaBProfile }.Any(profile => profile.ValueKind != JsonValueKind.Object) ||
            steps.Length == 0 || steps[0].Kind != "publish")
            throw new ArgumentException("Revisá la muestra, ventana, tiempos, perfiles, procedencia y publicación inicial.");
        if (Pace is not ("sequential" or "fixed") || PollSeconds >= DurationSeconds)
            throw new ArgumentException("Usá pace sequential o fixed y pollSeconds menor que durationSeconds.");
        var faults = Faults ?? [];
        foreach (var fault in faults)
            fault.Validate(DurationSeconds);
        if (faults.Select(fault => fault.Id).Distinct(StringComparer.Ordinal).Count() != faults.Length ||
            faults.Where(fault => fault.Kind == "broker-pause").GroupBy(fault => fault.Strategy)
                .Any(group => group.Any(fault => group.Any(other => fault != other &&
                    fault.FromSeconds < other.UntilSeconds && other.FromSeconds < fault.UntilSeconds))))
            throw new ArgumentException("Usá IDs de fallo únicos y ventanas de pausa de broker sin solapamiento.");

        var state = "empty";
        var previousOffset = 0;
        foreach (var step in steps)
        {
            if (step.AtSeconds < previousOffset || step.AtSeconds >= DurationSeconds)
                throw new ArgumentException("Los offsets deben estar ordenados y quedar dentro de DurationSeconds.");
            previousOffset = step.AtSeconds;
            state = (state, step.Kind) switch
            {
                ("empty", "publish") or ("removed", "republish") or ("closed", "open") => "published",
                ("published", "close") => "closed",
                ("published" or "closed", "remove") => "removed",
                ("published" or "closed", "content" or "price" or "availability" or "calendar") => state,
                _ => throw new ArgumentException($"Operación {step.Kind} inválida en estado {state}.")
            };
            if (step.Kind == "content" && (string.IsNullOrWhiteSpace(step.NamePrefix) || step.NamePrefix.Length > 149) ||
                (step.Kind is "price" or "calendar") && (step.Price is not decimal price || price < 0.01m ||
                    price > 9999999999.99m || decimal.Round(price, 2) != price) ||
                (step.Kind is "availability" or "calendar") &&
                    (step.DayOffset is not int day || day < 0 || day >= Until.DayNumber - From.DayNumber))
                throw new ArgumentException($"Parámetros inválidos para {step.Kind}.");
        }
    }
}

internal sealed record Fault(string Id, string Kind, int FromSeconds, int UntilSeconds,
    string? Destination = null, string? Method = null, string? PathPrefix = null, string? PathSuffix = null,
    int? DelayMilliseconds = null, int? MaxHits = null, string? Strategy = null)
{
    public bool AppliesTo(string strategy) => Strategy is null || Strategy == strategy;

    public void Validate(int duration)
    {
        var delay = Kind is "latency" or "timeout" or "reorder";
        var broker = Kind == "broker-pause";
        if (string.IsNullOrWhiteSpace(Id) || FromSeconds < 0 || FromSeconds >= UntilSeconds || UntilSeconds >= duration ||
            Kind is not ("unavailable" or "latency" or "timeout" or "http429" or "http5xx" or "unknown" or "duplicate" or "reorder" or "broker-pause") ||
            (delay ? DelayMilliseconds is not (>= 1 and <= 120000) : DelayMilliseconds.HasValue) ||
            (Kind == "reorder" && MaxHits != 1) || MaxHits is <= 0 ||
            (broker ? Strategy is not ("e2" or "e3") : Strategy is not (null or "e1" or "e2" or "e3")) ||
            (broker ? Destination is not null || Method is not null || PathPrefix is not null ||
                      PathSuffix is not null || MaxHits.HasValue : Destination is not (null or "ota-a" or "ota-b")) ||
            PathPrefix is not null && !PathPrefix.StartsWith('/') ||
            PathSuffix is not null && !PathSuffix.StartsWith('/') ||
            Method is not (null or "GET" or "POST" or "PUT" or "DELETE"))
            throw new ArgumentException($"Configuración inválida del fallo {Id}.");
    }
}

internal sealed record Step(string Kind, int AtSeconds, string? NamePrefix = null, decimal? Price = null, int? DayOffset = null)
{
    public bool IsSupersededBy(Step later) => later.PublicationCommand is not null || (Kind switch
    {
        "publish" or "republish" => true,
        "content" => later.Kind == "content",
        "price" => later.Kind is "price" or "calendar",
        "availability" => (later.Kind is "calendar" or "availability") && later.DayOffset == DayOffset,
        "calendar" => later.Kind is "price" or "calendar" ||
            later.Kind == "availability" && later.DayOffset == DayOffset,
        _ => false
    });

    [JsonIgnore]
    public string? PublicationCommand => Kind switch
    {
        "publish" or "republish" => "Publish",
        "close" => "Close",
        "open" => "Open",
        "remove" => "Remove",
        _ => null
    };
}

internal sealed record Channel(long Id, string Code);
internal sealed record Property(string Id, Guid ResourceId, Guid RateId);

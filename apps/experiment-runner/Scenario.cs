using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExperimentRunner;

internal sealed record Scenario(string Name, DateOnly From, DateOnly Until, string Seed, int SampleSize,
    string Workload, string PmsDump, string OtaADump, string OtaBDump, string Dataset,
    JsonElement Profile, JsonElement OtaAProfile, JsonElement OtaBProfile,
    int DurationSeconds = 600, int PollSeconds = 2, int BatchIntervalSeconds = 10, int SetupSeconds = 300)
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
                ("published" or "closed", "content" or "price" or "availability") => state,
                _ => throw new ArgumentException($"Operación {step.Kind} inválida en estado {state}.")
            };
            if (step.Kind == "content" && (string.IsNullOrWhiteSpace(step.NamePrefix) || step.NamePrefix.Length > 149) ||
                step.Kind == "price" && (step.Price is not decimal price || price < 0.01m ||
                    price > 9999999999.99m || decimal.Round(price, 2) != price) ||
                step.Kind == "availability" && (step.DayOffset is not int day || day < 0 || day >= Until.DayNumber - From.DayNumber))
                throw new ArgumentException($"Parámetros inválidos para {step.Kind}.");
        }
    }
}

internal sealed record Step(string Kind, int AtSeconds, string? NamePrefix = null, decimal? Price = null, int? DayOffset = null)
{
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

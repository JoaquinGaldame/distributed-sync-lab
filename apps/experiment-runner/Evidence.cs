using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ExperimentRunner;

internal sealed record Mutation(string PropertyId, string? Destination, DateTimeOffset ConfirmedAtUtc,
    Guid? OperationId, object Values);

internal sealed class Phase(int index, Step step)
{
    public int Index { get; } = index;
    public Step Step { get; } = step;
    public Guid? RequestId { get; set; }
    public DateTimeOffset? ActivationAcceptedAtUtc { get; set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? ObservedAtUtc { get; set; }
    public List<Mutation> Mutations { get; } = [];
}

internal sealed class RunResult(string id, string strategy, Scenario scenario)
{
    public string Id { get; } = id;
    public string Strategy { get; } = strategy;
    public Scenario Scenario { get; } = scenario;
    public DateTimeOffset CreatedAtUtc { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? WorkloadStartedAtUtc { get; set; }
    public DateTimeOffset FinishedAtUtc { get; set; }
    public string Status { get; set; } = "preparing";
    public string? Error { get; set; }
    public Dictionary<string, string> InputSha256 { get; } = [];
    public Property[] Sample { get; set; } = [];
    public Channel[] Channels { get; set; } = [];
    public List<Phase> Phases { get; } = [];
    public List<string> CollectionErrors { get; } = [];
}

internal sealed record Entry(DateTimeOffset AtUtc, Guid Cycle, string? Property, string? Destination,
    string? Phase, string? Outcome, string? Dimension, Guid? OperationId)
{
    public static IEnumerable<Entry> Read(string journal)
    {
        var lines = journal.Split('\n');
        // Un journal activo puede terminar en una escritura que aún no tiene salto de línea.
        foreach (var line in lines.Take(lines.Length - 1).Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            if (!row.TryGetProperty("atUtc", out var time) || !row.TryGetProperty("cycle", out var cycle))
                continue;
            yield return new(time.GetDateTimeOffset(), cycle.GetGuid(), Text("propertyId"), Text("destination"),
                Text("phase"), Text("outcome"), Text("dimension"),
                Text("operationId") is { } operation ? Guid.Parse(operation) : null);

            string? Text(string name) =>
                row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
    }

    public static bool Observed(string strategy, Phase phase, string[] sample, IEnumerable<Entry> entries)
    {
        if (strategy != "e1")
        {
            var cycle = entries.Where(row => row.Cycle == phase.RequestId && row.Outcome == "verified").ToArray();
            if (strategy == "e2" && !cycle.Any(row => row.Phase == "delivery"))
                return false;
            var verified = cycle.Where(row => row.Phase == "destination-result")
                .Select(row => (row.Property, row.Destination)).ToHashSet();
            return sample.All(id => verified.Contains((id, "ota-a")) && verified.Contains((id, "ota-b")));
        }

        if (phase.Step.Kind == "remove")
        {
            var completed = entries.Where(row => row.Phase == "pms-result" && row.Outcome == "verified")
                .Select(row => row.OperationId).ToHashSet();
            return phase.Mutations.All(mutation => completed.Contains(mutation.OperationId));
        }

        // El primer barrido posterior al commit puede haber leído una versión previa.
        var lastCommit = phase.Mutations.Max(mutation => mutation.ConfirmedAtUtc);
        var cycles = entries.Where(row => row.AtUtc >= lastCommit).GroupBy(row => row.Cycle)
            .Skip(phase.Index == 1 ? 0 : 1);
        foreach (var cycle in cycles)
        {
            var verified = cycle.Where(row => row.Outcome == "verified")
                .Select(row => (row.Property, row.Destination, row.Phase, row.Dimension)).ToHashSet();
            if (sample.All(id => Verified(id, "ota-a") && Verified(id, "ota-b")))
                return true;

            bool Verified(string id, string destination) =>
                verified.Contains((id, destination, "content", null))
                && verified.Contains((id, destination, "result", "price"))
                && verified.Contains((id, destination, "result", "availability"))
                && (phase.Step.Kind is not ("open" or "close") || verified.Contains((id, destination, "lifecycle", null)));
        }
        return false;
    }

    public static void Export(string directory, RunResult result)
    {
        File.WriteAllText(Path.Combine(directory, "run.json"), JsonSerializer.Serialize(result, Scenario.Json));
        using var csv = new StreamWriter(Path.Combine(directory, "phases.csv"), false, new UTF8Encoding(false));
        csv.WriteLine("run_id,strategy,run_status,phase,operation,at_seconds,source_confirmations,first_confirmed_utc,last_confirmed_utc,activation_accepted_utc,observed_utc");
        foreach (var phase in result.Phases)
        {
            var times = phase.Mutations.Select(mutation => (DateTimeOffset?)mutation.ConfirmedAtUtc).ToArray();
            csv.WriteLine(string.Join(',', new[]
            {
                result.Id, result.Strategy, result.Status, Number(phase.Index), phase.Step.Kind, Number(phase.Step.AtSeconds),
                Number(times.Length), Timestamp(times.Length == 0 ? null : times.Min()),
                Timestamp(times.Length == 0 ? null : times.Max()),
                Timestamp(phase.ActivationAcceptedAtUtc), Timestamp(phase.ObservedAtUtc)
            }));
        }

        static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
        static string? Timestamp(DateTimeOffset? value) => value?.ToString("O", CultureInfo.InvariantCulture);
    }
}

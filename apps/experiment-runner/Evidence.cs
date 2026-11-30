using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExperimentRunner;

internal sealed record Mutation(string PropertyId, string? Destination, DateTimeOffset ConfirmedAtUtc,
    Guid? OperationId, object Values);

internal sealed class Phase(int index, Step step)
{
    public int Index { get; } = index;
    public Step Step { get; } = step;
    public Guid? RequestId { get; set; }
    public DateTimeOffset? ActivationStartedAtUtc { get; set; }
    public DateTimeOffset? ActivationAcceptedAtUtc { get; set; }
    public string? ActivationError { get; set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? ObservedAtUtc { get; set; }
    public ExpectedTarget[]? Expected { get; set; }
    public List<Mutation> Mutations { get; } = [];
    internal TaskCompletionSource Verified { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Dictionary<(string Property, string Destination), DateTimeOffset> Matched { get; } = [];
    internal HashSet<(string Property, string Destination, string Id)> ObservedIds { get; } = [];
}

internal sealed class RunResult(string id, string strategy, Scenario scenario)
{
    public string Id { get; } = id;
    public string Strategy { get; } = strategy;
    public Scenario Scenario { get; } = scenario;
    public DateTimeOffset CreatedAtUtc { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? WorkloadStartedAtUtc { get; set; }
    public DateTimeOffset? MeasurementEndedAtUtc { get; set; }
    public DateTimeOffset FinishedAtUtc { get; set; }
    public DateTimeOffset? FinalStableAtUtc { get; set; }
    public Observation? FinalObservation { get; set; }
    public string Status { get; set; } = "preparing";
    public string? Error { get; set; }
    public Dictionary<string, string> InputSha256 { get; } = [];
    public Property[] Sample { get; set; } = [];
    public Channel[] Channels { get; set; } = [];
    public List<Phase> Phases { get; } = [];
    public List<BrokerOutage> BrokerOutages { get; } = [];
    public List<string> CollectionErrors { get; } = [];
    [JsonIgnore]
    public bool StrategyStarted { get; set; }
}

internal sealed record OperationResult(int Phase, string Kind, string PropertyId, string Destination,
    DateTimeOffset? SourceConfirmedAtUtc, DateTimeOffset? ObservedAtUtc, string Outcome, double? LatencySeconds);

internal sealed record FaultResult(string Id, string Kind, string? Destination, int? MatchedRequests, int? Applied,
    DateTimeOffset? RecoveryClockAtUtc, DateTimeOffset? RecoveredAtUtc, double? RecoverySeconds);

internal static class Entry
{
    internal static readonly JsonSerializerOptions Compact = new(Scenario.Json) { WriteIndented = false };

    public static void Export(string directory, RunResult result, (string Service, string File)[] journals)
    {
        WriteJson("run.json", result);
        var epoch = result.WorkloadStartedAtUtc;
        var deadline = epoch?.AddSeconds(result.Scenario.DurationSeconds);
        var stopped = result.MeasurementEndedAtUtc ?? result.FinishedAtUtc;
        var end = deadline.HasValue && deadline.Value < stopped ? deadline.Value : stopped;
        var duration = (end - epoch)?.TotalSeconds;
        var operations = (from phase in result.Phases
                          from property in result.Sample
                          from channel in result.Channels
                          select Operation(phase, property, channel)).ToArray();
        var confirmed = operations.Where(operation => operation.SourceConfirmedAtUtc.HasValue).ToArray();
        var verified = confirmed.Where(operation => operation.ObservedAtUtc.HasValue).ToArray();
        var confirmedUnits = confirmed.GroupBy(operation => (operation.Phase, operation.PropertyId))
            .Where(group => group.Count() == result.Channels.Length).ToArray();
        var verifiedUnits = confirmedUnits.Count(group => group.All(operation => operation.ObservedAtUtc.HasValue));
        var observation = result.FinalObservation;
        var observedTargets = observation?.Targets.Count(target => target.MatchesAll);
        var finalRate = observation is null || observation.Phase != result.Phases.Count || observation.Targets.Length == 0
            ? (double?)null : (double)observedTargets!.Value / observation.Targets.Length;
        var knownDuplicates = observation?.Targets.All(target => target.Duplicates.HasValue) == true
            ? observation.Targets.Sum(target => target.Duplicates!.Value) : (int?)null;
        var lastCommit = confirmed.Select(operation => operation.SourceConfirmedAtUtc).Max();
        var traffic = ReadTraffic(Path.Combine(directory, "traffic.jsonl"));
        var journal = ReadStrategyEvents(directory, journals);
        var timeline = ReadObservations(Path.Combine(directory, "observations.jsonl"));
        var faultResults = (result.Scenario.Faults ?? []).Where(fault => fault.AppliesTo(result.Strategy))
            .Select(fault => MeasureFault(fault, result, traffic, timeline)).ToArray();
        var ingress = traffic?.Where(row => row.Event == "ingress" && row.AtUtc >= epoch && row.AtUtc <= end).ToArray();
        var sends = traffic?.Where(row => row.Event == "forward" && row.AtUtc >= epoch && row.AtUtc <= end).ToArray();
        var deliveries = journal?.Where(row => row.Phase == "delivery" && row.Outcome == "attempted" &&
            row.AtUtc >= epoch && row.AtUtc <= end).ToArray();
        long? httpAttempts = epoch is null ? null : ingress?.LongLength;
        long? externalHttpRequests = epoch is null ? null : sends?.LongLength;
        long? externalWriteRequests = epoch is null ? null :
            sends?.LongCount(row => OtaProxy.IsWrite(row.Method, row.Path));
        long? nativeAttempts = epoch is null || result.Strategy == "e1" ? null : deliveries?.LongLength;
        long? nativeRetries = epoch is null || result.Strategy == "e1" ? null :
            deliveries?.LongCount(row => row.Attempt > 1);
        var summaries = journal?.Where(row => row.AtUtc >= epoch && row.AtUtc <= end)
            .GroupBy(row => (row.Phase, row.Outcome))
            .Select(group => new { group.Key.Phase, group.Key.Outcome, Count = group.LongCount() }).ToArray();
        var convergenceSeconds = (result.FinalStableAtUtc - lastCommit)?.TotalSeconds;
        var operationConvergenceRate = confirmedUnits.Length == 0 ? (double?)null :
            (double)verifiedUnits / confirmedUnits.Length;
        var throughputPerSecond = duration is > 0 ? verifiedUnits / duration : null;
        var externalDuplicates = observation is { UnmatchedA: 0, UnmatchedB: 0 } ? knownDuplicates : null;

        WriteJson("metrics.json", new
        {
            result.Id, result.Strategy, result.Scenario.Pace, result.Status, ObservationSeconds = duration,
            ConvergenceSeconds = convergenceSeconds, FinalTargetConvergenceRate = finalRate, operationConvergenceRate,
            ConfirmedWorkloadUnits = confirmedUnits.Length, VerifiedWorkloadUnits = verifiedUnits,
            throughputPerSecond, httpAttempts, externalHttpRequests, externalWriteRequests,
            NativeDeliveryAttempts = nativeAttempts, NativeDeliveryRetries = nativeRetries,
            externalDuplicates, KnownExternalDuplicates = knownDuplicates,
            UnattributedA = observation?.UnmatchedA, UnattributedB = observation?.UnmatchedB,
            JournalOutcomes = summaries, Operations = operations, Faults = faultResults
        });
        WriteCsv("metrics.csv", ["run_id", "strategy", "pace", "status", "observation_seconds", "convergence_seconds",
                "final_target_convergence_rate", "operation_convergence_rate", "confirmed_units", "verified_units",
                "throughput_units_per_second", "http_attempts", "external_http_requests", "external_write_requests",
                "native_delivery_attempts", "native_delivery_retries", "external_duplicates", "known_external_duplicates",
                "unattributed_a", "unattributed_b"],
            [[result.Id, result.Strategy, result.Scenario.Pace, result.Status, duration, convergenceSeconds, finalRate,
                operationConvergenceRate, confirmedUnits.Length, verifiedUnits, throughputPerSecond, httpAttempts,
                externalHttpRequests, externalWriteRequests, nativeAttempts, nativeRetries, externalDuplicates,
                knownDuplicates, observation?.UnmatchedA, observation?.UnmatchedB]]);
        WriteCsv("operations.csv", ["phase", "operation", "property_id", "destination", "source_confirmed_utc",
                "observed_utc", "outcome", "latency_seconds"],
            operations.Select(operation => new object?[] { operation.Phase, operation.Kind, operation.PropertyId,
                operation.Destination, operation.SourceConfirmedAtUtc, operation.ObservedAtUtc, operation.Outcome,
                operation.LatencySeconds }));
        WriteCsv("faults.csv", ["id", "kind", "destination", "matched_requests", "applied", "recovery_clock_utc",
                "recovered_utc", "recovery_seconds"],
            faultResults.Select(fault => new object?[] { fault.Id, fault.Kind, fault.Destination, fault.MatchedRequests,
                fault.Applied, fault.RecoveryClockAtUtc, fault.RecoveredAtUtc, fault.RecoverySeconds }));
        WriteCsv("phases.csv", ["run_id", "strategy", "run_status", "phase", "operation", "at_seconds", "started_utc",
                "start_delay_seconds", "source_confirmations", "first_confirmed_utc", "last_confirmed_utc",
                "activation_started_utc", "activation_accepted_utc", "activation_error", "observed_utc"],
            result.Phases.Select(phase => new object?[] { result.Id, result.Strategy, result.Status, phase.Index,
                phase.Step.Kind, phase.Step.AtSeconds, phase.StartedAtUtc,
                (phase.StartedAtUtc - epoch?.AddSeconds(phase.Step.AtSeconds))?.TotalSeconds, phase.Mutations.Count,
                phase.Mutations.Select(mutation => (DateTimeOffset?)mutation.ConfirmedAtUtc).Min(),
                phase.Mutations.Select(mutation => (DateTimeOffset?)mutation.ConfirmedAtUtc).Max(),
                phase.ActivationStartedAtUtc, phase.ActivationAcceptedAtUtc, phase.ActivationError, phase.ObservedAtUtc }));

        OperationResult Operation(Phase phase, Property property, Channel channel)
        {
            bool Applies(Mutation mutation) => mutation.PropertyId == property.Id &&
                (mutation.Destination is null || channel.Code == mutation.Destination);
            var commit = phase.Mutations.Where(Applies).Select(mutation => (DateTimeOffset?)mutation.ConfirmedAtUtc).Max();
            DateTimeOffset? match = phase.Matched.TryGetValue((property.Id, channel.Code), out var time) ? time : null;
            var outcome = commit is null ? "not_confirmed" : match.HasValue ? "verified" :
                result.Phases.Skip(phase.Index).Any(later =>
                    phase.Step.IsSupersededBy(later.Step) && later.Mutations.Any(Applies)) ? "superseded" : "unverified";
            return new(phase.Index, phase.Step.Kind, property.Id, channel.Code, commit, match, outcome,
                (match - commit)?.TotalSeconds);
        }

        void WriteJson<T>(string name, T data) =>
            File.WriteAllText(Path.Combine(directory, name), JsonSerializer.Serialize(data, Scenario.Json));

        void WriteCsv(string name, string[] header, IEnumerable<object?[]> rows)
        {
            using var writer = new StreamWriter(Path.Combine(directory, name), false, new UTF8Encoding(false));
            writer.WriteLine(string.Join(',', header));
            foreach (var row in rows)
                writer.WriteLine(string.Join(',', row.Select(Cell)));
        }
    }

    private static string Cell(object? value)
    {
        var text = value switch
        {
            null => "",
            DateTimeOffset time => time.ToString("O", CultureInfo.InvariantCulture),
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };
        return text.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }

    private static ProxyEntry[]? ReadTraffic(string path) => File.Exists(path)
        ? Lines(path).Select(line => JsonSerializer.Deserialize<ProxyEntry>(line, Compact)!).ToArray() : null;

    private static Observation[] ReadObservations(string path) => File.Exists(path)
        ? Lines(path).Select(line => JsonSerializer.Deserialize<Observation>(line, Compact)!).ToArray() : [];

    private static IEnumerable<string> Lines(string path) => File.ReadLines(path)
        .Where(line => line.Length > 0 && line[0] == '{' && line.TrimEnd().EndsWith('}'));

    private sealed record JournalEntry(DateTimeOffset AtUtc, string Phase, string Outcome, long? Attempt);

    private static JournalEntry[]? ReadStrategyEvents(string directory, (string Service, string File)[] journals)
    {
        var paths = journals.Select(journal => Path.Combine(directory, journal.File)).ToArray();
        if (paths.Any(path => !File.Exists(path)))
            return null;
        var events = new List<JournalEntry>();
        foreach (var line in paths.SelectMany(Lines))
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            if (!row.TryGetProperty("phase", out var phase) || phase.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("outcome", out var outcome) || outcome.ValueKind != JsonValueKind.String)
                continue;
            long? attempt = row.TryGetProperty("attempt", out var number) && number.ValueKind == JsonValueKind.Number
                ? number.GetInt64() : null;
            if (attempt is null && row.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.Object &&
                detail.TryGetProperty("attempt", out var deliveryAttempt))
                attempt = deliveryAttempt.GetInt64();
            events.Add(new(row.GetProperty("atUtc").GetDateTimeOffset(), phase.GetString()!, outcome.GetString()!, attempt));
        }
        return events.ToArray();
    }

    private static FaultResult MeasureFault(Fault fault, RunResult result, ProxyEntry[]? traffic, Observation[] timeline)
    {
        var epoch = result.WorkloadStartedAtUtc;
        var starts = epoch?.AddSeconds(fault.FromSeconds);
        var ends = epoch?.AddSeconds(fault.UntilSeconds);
        int? matched = null;
        int? count = null;
        DateTimeOffset? firstEffect = null;
        DateTimeOffset? recoveryClock = null;
        if (fault.Kind == "broker-pause")
        {
            var outage = result.BrokerOutages.SingleOrDefault(outage => outage.Id == fault.Id);
            count = epoch.HasValue ? outage is null ? 0 : 1 : null;
            firstEffect = outage?.PausedAtUtc;
            recoveryClock = outage?.ResumedAtUtc;
        }
        else if (traffic is not null && epoch.HasValue)
        {
            var forwards = traffic.Where(row => row.Event == "forward").ToArray();
            var affected = traffic.Where(row => row.FaultId == fault.Id).GroupBy(row => row.RequestId).ToArray();
            matched = affected.Length;
            var applied = affected.Where(request => Applied(request, forwards)).ToArray();
            count = applied.Length;
            firstEffect = applied.SelectMany(request => request).Select(row => (DateTimeOffset?)row.AtUtc).Min();
            var lastFinish = applied.SelectMany(request => request).Where(row => row.Event == "finish")
                .Select(row => (DateTimeOffset?)row.AtUtc).Max();
            if (lastFinish.HasValue && applied.All(request => request.Any(row => row.Event == "finish")))
                recoveryClock = lastFinish > ends ? lastFinish : ends;
        }

        var affectedPhase = timeline.FirstOrDefault(scan =>
            scan.AtUtc >= (firstEffect ?? starts) && scan.AtUtc <= recoveryClock &&
            Targets(scan).Any(target => target.Issue is null && !target.MatchesAll));
        var recovery = affectedPhase is null ? null : timeline.FirstOrDefault(scan =>
            scan.Phase == affectedPhase.Phase && scan.AtUtc >= recoveryClock && scan.WritesStable &&
            Targets(scan).All(target => target.MatchesAll));
        return new(fault.Id, fault.Kind, fault.Destination, matched, count, recoveryClock, recovery?.AtUtc,
            (recovery?.AtUtc - recoveryClock)?.TotalSeconds);

        IEnumerable<TargetObservation> Targets(Observation scan) => scan.Targets
            .Where(target => fault.Destination is null || target.Destination == fault.Destination);

        bool Applied(IGrouping<long, ProxyEntry> request, ProxyEntry[] forwards) => fault.Kind switch
        {
            "unknown" => request.Any(row => row.Event == "response_discarded"),
            "duplicate" => request.Any(row => row.Event == "forward" && row.Copy == 2),
            "reorder" => request.FirstOrDefault(row => row.Event == "forward") is { } delayed &&
                forwards.Any(row => row.Destination == delayed.Destination && row.Method == delayed.Method &&
                    row.Path == delayed.Path && row.RequestId > delayed.RequestId && row.AtUtc < delayed.AtUtc),
            "http429" or "http5xx" => request.Any(row => row.Event == "proxy_response"),
            _ => request.Any(row => row.Event == "ingress")
        };
    }
}

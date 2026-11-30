using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ExperimentRunner;

internal sealed record BrokerOutage(string Id, DateTimeOffset PausedAtUtc)
{
    public DateTimeOffset? ResumedAtUtc { get; set; }
}

internal sealed class Execution(Lab lab, Workload workload, Convergence verifier, HttpClient http,
    Uri proxy, Uri? activation, RunResult result, string directory)
{
    private readonly object gate = new();
    private readonly Stopwatch clock = new();
    private Phase? current;
    private long generation;
    private Task activations = Task.CompletedTask;
    private readonly TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task RunAsync(CancellationToken shutdown)
    {
        var scenario = result.Scenario;
        var faults = (scenario.Faults ?? []).Where(fault => fault.AppliesTo(result.Strategy)).ToArray();
        var brokerFaults = faults.Where(fault => fault.Kind == "broker-pause").OrderBy(fault => fault.FromSeconds).ToArray();
        var faultsEnd = faults.Select(fault => fault.UntilSeconds).DefaultIfEmpty(0).Max();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        var token = stop.Token;
        clock.Start();
        var epoch = DateTimeOffset.UtcNow;
        stop.CancelAfter(TimeSpan.FromSeconds(scenario.DurationSeconds));
        using var armed = await http.PostAsJsonAsync(new Uri(proxy, "/arm"), epoch, token);
        armed.EnsureSuccessStatusCode();
        result.WorkloadStartedAtUtc = epoch;
        result.Status = "running";
        await using var observations = new StreamWriter(Path.Combine(directory, "observations.jsonl"))
        {
            AutoFlush = true
        };
        Task[] monitors = [CancelOnFailureAsync(ObserveAsync), CancelOnFailureAsync(ApplyWorkloadAsync),
            CancelOnFailureAsync(ApplyBrokerFaultsAsync)];
        try
        {
            if (scenario.Pace == "fixed")
                await WaitUntilAsync(scenario.DurationSeconds, token);
            else
                await settled.Task.WaitAsync(token);
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested) { }
        finally
        {
            result.MeasurementEndedAtUtc = DateTimeOffset.UtcNow;
            await stop.CancelAsync();
            try
            {
                try
                {
                    await Task.WhenAll(monitors);
                }
                finally
                {
                    await activations;
                }
            }
            catch (OperationCanceledException) when (!shutdown.IsCancellationRequested) { }
        }

        shutdown.ThrowIfCancellationRequested();
        await ConfirmCutoffAsync(shutdown);
        result.Status = result.FinalStableAtUtc.HasValue && result.Phases.All(phase => phase.Expected is not null)
            ? "completed" : "timed_out";

        async Task ApplyWorkloadAsync()
        {
            foreach (var phase in result.Phases)
            {
                await WaitUntilAsync(phase.Step.AtSeconds, token);
                token.ThrowIfCancellationRequested();
                lock (gate)
                {
                    current = null;
                    generation++;
                    result.FinalStableAtUtc = null;
                }
                phase.StartedAtUtc = DateTimeOffset.UtcNow;
                Console.WriteLine($"Fase {phase.Index} · {phase.Step.Kind}");
                await workload.ApplyAsync(phase, result.Sample, result.Channels, token);
                activations = ActivateAfterAsync(activations, phase, token);
                phase.Expected = await verifier.CaptureAsync(phase, result.Phases.Take(phase.Index - 1), result.Sample,
                    result.Channels, token);
                lock (gate)
                    current = phase;
                if (scenario.Pace == "sequential")
                    await phase.Verified.Task.WaitAsync(token);
            }
        }

        async Task ObserveAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(scenario.PollSeconds));
            Observation? prior = null;
            DateTimeOffset? stableSince = null;
            do
            {
                Phase? phase;
                long version;
                lock (gate)
                    (phase, version) = (current, generation);
                if (phase is null)
                    continue;
                var scan = await verifier.ObserveAsync(phase, token);
                var lifecycleConfirmed = scan.MatchesAll && await workload.CommandsSucceededAsync(
                    result.Phases.Take(phase.Index).Last(item => item.Step.PublicationCommand is not null), token);
                scan = scan with { PmsLifecycleConfirmed = scan.MatchesAll ? lifecycleConfirmed : null };
                token.ThrowIfCancellationRequested();
                lock (gate)
                {
                    if (version != generation)
                        continue;
                    result.FinalObservation = scan;
                    foreach (var target in scan.Targets)
                        if (target.ExternalId is { } externalId)
                            phase.ObservedIds.Add((target.PropertyId, target.Destination, externalId));
                    foreach (var eligible in result.Phases.Take(phase.Index).Where(earlier =>
                                 !result.Phases.Skip(earlier.Index).Take(phase.Index - earlier.Index)
                                     .Any(later => earlier.Step.IsSupersededBy(later.Step))))
                    {
                        foreach (var target in scan.Targets.Where(target => target.Matches(eligible.Step.Kind)))
                            eligible.Matched.TryAdd((target.PropertyId, target.Destination), target.AtUtc);
                    }
                    if (lifecycleConfirmed && !phase.ObservedAtUtc.HasValue)
                    {
                        phase.ObservedAtUtc = scan.AtUtc;
                        phase.Verified.TrySetResult();
                    }
                    var candidate = lifecycleConfirmed && scan.WritesStable &&
                        scan.AtUtc >= epoch.AddSeconds(faultsEnd) && result.BrokerOutages.Count == brokerFaults.Length &&
                        result.BrokerOutages.All(outage => outage.ResumedAtUtc.HasValue);
                    if (!candidate || stableSince is null || prior is null || prior.Phase != scan.Phase ||
                        prior.WriteRevision != scan.WriteRevision)
                        stableSince = candidate ? scan.AtUtc : null;
                    if (phase.Index == result.Phases.Count)
                        result.FinalStableAtUtc = candidate && stableSince is { } since && since < scan.AtUtc ? since : null;
                    prior = scan;
                    if (result.FinalStableAtUtc.HasValue)
                        settled.TrySetResult();
                }
                await observations.WriteLineAsync(JsonSerializer.Serialize(scan, Entry.Compact));
            } while (await timer.WaitForNextTickAsync(token));
        }

        async Task ApplyBrokerFaultsAsync()
        {
            foreach (var fault in brokerFaults)
                await PauseBrokerAsync(fault);
        }

        async Task PauseBrokerAsync(Fault fault)
        {
            await WaitUntilAsync(fault.FromSeconds, token);
            token.ThrowIfCancellationRequested();
            BrokerOutage? outage = null;
            try
            {
                await lab.SetBrokerPausedAsync(true, token);
                outage = new(fault.Id, DateTimeOffset.UtcNow);
                lock (gate)
                    result.BrokerOutages.Add(outage);
                await WaitUntilAsync(fault.UntilSeconds, token);
            }
            finally
            {
                // La pausa pudo confirmarse en Docker justo al cancelar el comando.
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try
                {
                    await lab.SetBrokerPausedAsync(false, cleanup.Token);
                    if (outage is not null)
                        lock (gate)
                            outage.ResumedAtUtc = DateTimeOffset.UtcNow;
                }
                catch (InvalidOperationException) when (outage is null && token.IsCancellationRequested) { }
            }
        }

        async Task CancelOnFailureAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch
            {
                if (!token.IsCancellationRequested)
                    await stop.CancelAsync();
                throw;
            }
        }
    }

    private async Task ActivateAfterAsync(Task previous, Phase phase, CancellationToken token)
    {
        await previous;
        token.ThrowIfCancellationRequested();
        if (activation is null && phase.Index != 1)
            return;
        phase.ActivationStartedAtUtc = DateTimeOffset.UtcNow;
        try
        {
            if (activation is null)
            {
                result.StrategyStarted = true;
                await lab.StartStrategyAsync(http, token);
            }
            else
            {
                var requestId = Guid.NewGuid();
                phase.RequestId = requestId;
                using var response = await http.PostAsJsonAsync(new Uri(activation, "/synchronizations"),
                    new { requestId, propertyIds = result.Sample.Select(property => property.Id).ToArray() }, token);
                var receipt = await Workload.ReadAsync(response, HttpStatusCode.Accepted, token);
                if (receipt.GetProperty("requestId").GetGuid() != requestId)
                    throw new InvalidOperationException("La activación devolvió un identificador inesperado.");
            }
            phase.ActivationAcceptedAtUtc = DateTimeOffset.UtcNow;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            phase.ActivationError = "La observación terminó sin confirmar la activación.";
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or JsonException ||
                                     error is OperationCanceledException && !token.IsCancellationRequested)
        {
            phase.ActivationError = error.Message;
        }
    }

    private async Task ConfirmCutoffAsync(CancellationToken shutdown)
    {
        if (result.FinalStableAtUtc is null || result.FinalObservation is not { } observed)
            return;
        using var cutoff = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        cutoff.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var status = await http.GetFromJsonAsync<ProxyState>(new Uri(proxy, "/status"), cutoff.Token);
            if (status is not { ActiveWrites: 0 } || status.WriteRevision != observed.WriteRevision)
                result.FinalStableAtUtc = null;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException ||
                                      error is OperationCanceledException && !shutdown.IsCancellationRequested)
        {
            result.FinalStableAtUtc = null;
        }
    }

    private Task WaitUntilAsync(int seconds, CancellationToken token)
    {
        var delay = TimeSpan.FromSeconds(seconds) - clock.Elapsed;
        return delay > TimeSpan.Zero ? Task.Delay(delay, token) : Task.CompletedTask;
    }
}

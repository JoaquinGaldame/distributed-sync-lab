using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ExperimentRunner;

using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, signal) =>
{
    signal.Cancel = true;
    shutdown.Cancel();
};

try
{
    if (args.Length != 3 || args[0] != "run" || args[2] is not ("e1" or "e2" or "e3"))
    {
        Console.Error.WriteLine("Uso desde la raíz: ExperimentRunner run experiments/scenarios/<escenario>.json e1|e2|e3");
        return 2;
    }

    var root = Directory.GetCurrentDirectory();
    if (!File.Exists(Path.Combine(root, "compose.yaml")) || !Directory.Exists(Path.Combine(root, "experiments")))
        throw new InvalidOperationException("Ejecutá el Runner desde la raíz de distributed-sync-lab.");

    var strategy = args[2];
    var scenarioPath = Resolve(args[1]);
    var scenario = await LoadAsync<Scenario>(scenarioPath);
    var workloadPath = Resolve(scenario.Workload);
    var steps = await LoadAsync<Step[]>(workloadPath);
    scenario.Validate(steps);
    var dumps = new[] { Resolve(scenario.PmsDump), Resolve(scenario.OtaADump), Resolve(scenario.OtaBDump) };
    var id = $"sync-run-{Guid.NewGuid():N}";
    var directory = Path.Combine(root, "results", "raw", id);
    Directory.CreateDirectory(directory);
    var lab = new Lab(root, directory, id, strategy);
    var result = new RunResult(id, strategy, scenario);
    result.Phases.AddRange(steps.Select((step, index) => new Phase(index + 1, step)));
    Console.WriteLine($"Corrida {id} en {directory}");
    var prepared = false;
    var strategyStarted = false;
    try
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        setup.CancelAfter(TimeSpan.FromSeconds(scenario.SetupSeconds));
        foreach (var (label, file) in new[]
        {
            ("scenario", scenarioPath), ("workload", workloadPath), ("pms", dumps[0]), ("otaA", dumps[1]), ("otaB", dumps[2])
        })
        {
            await using var input = File.OpenRead(file);
            result.InputSha256[label] = Convert.ToHexString(await SHA256.HashDataAsync(input, setup.Token));
        }
        lab.Prepare();
        prepared = true;
        await using var database = await lab.RestoreAsync(dumps, setup.Token);
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        var pms = await lab.StartApisAsync(http, setup.Token);
        var workload = new Workload(database, http, pms, scenario);
        (result.Sample, result.Channels) = await workload.SelectAsync(setup.Token);
        var propertyIds = result.Sample.Select(property => property.Id).ToArray();
        lab.Configure(scenario, propertyIds, result.Channels);

        Uri? activation = null;
        if (strategy == "e1")
            await lab.BuildBatchAsync(setup.Token);
        else
        {
            strategyStarted = true;
            activation = await lab.StartStrategyAsync(http, setup.Token);
        }

        using var run = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        run.CancelAfter(TimeSpan.FromSeconds(scenario.DurationSeconds));
        var clock = Stopwatch.StartNew();
        result.WorkloadStartedAtUtc = DateTimeOffset.UtcNow;
        result.Status = "running";
        foreach (var phase in result.Phases)
        {
            var wait = TimeSpan.FromSeconds(phase.Step.AtSeconds) - clock.Elapsed;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, run.Token);
            phase.StartedAtUtc = DateTimeOffset.UtcNow;
            Console.WriteLine($"Fase {phase.Index} · {phase.Step.Kind}");
            await workload.ApplyAsync(phase, result.Sample, result.Channels, run.Token);
            if (activation is not null)
            {
                var requestId = Guid.NewGuid();
                phase.RequestId = requestId;
                using var response = await http.PostAsJsonAsync(new Uri(activation, "/synchronizations"),
                    new { requestId, propertyIds }, run.Token);
                var receipt = await Workload.ReadAsync(response, HttpStatusCode.Accepted, run.Token);
                if (receipt.GetProperty("requestId").GetGuid() != requestId)
                    throw new InvalidOperationException("La activación devolvió un identificador inesperado.");
                phase.ActivationAcceptedAtUtc = DateTimeOffset.UtcNow;
            }
            else if (!strategyStarted)
            {
                strategyStarted = true;
                await lab.StartStrategyAsync(http, run.Token);
            }

            while (true)
            {
                var entries = await lab.ReadJournalsAsync(run.Token);
                if (Entry.Observed(strategy, phase, propertyIds, entries) &&
                    await workload.CommandsSucceededAsync(phase, run.Token))
                    break;
                await Task.Delay(TimeSpan.FromSeconds(scenario.PollSeconds), run.Token);
            }
            phase.ObservedAtUtc = DateTimeOffset.UtcNow;
        }
        result.Status = "completed";
    }
    catch (OperationCanceledException)
    {
        result.Status = shutdown.IsCancellationRequested ? "cancelled"
            : result.WorkloadStartedAtUtc.HasValue ? "timed_out" : "setup_timed_out";
    }
    catch (Exception error)
    {
        result.Status = "failed";
        result.Error = error.Message;
    }
    finally
    {
        result.FinishedAtUtc = DateTimeOffset.UtcNow;
        if (prepared)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await CollectAsync(async () => { await lab.ComposeAsync(cleanup.Token, "stop"); });
            if (strategyStarted)
            {
                foreach (var (service, file) in lab.Journals)
                {
                    var output = Path.Combine(directory, file);
                    await CollectAsync(async () =>
                    {
                        await lab.ComposeAsync(cleanup.Token, "cp", $"{service}:/app/state/{file}", output);
                    });
                }
            }
            await CollectAsync(async () =>
            {
                var logs = await lab.ComposeAsync(cleanup.Token, "logs", "--no-color", "--timestamps");
                await File.WriteAllTextAsync(Path.Combine(directory, "compose.log"), logs, cleanup.Token);
            });
            if (result.CollectionErrors.Count == 0)
                await CollectAsync(async () => { await lab.ComposeAsync(cleanup.Token, "down", "--volumes"); });
        }
        Entry.Export(directory, result);
    }

    Console.WriteLine($"Resultado {result.Status}. Consultá {Path.Combine(directory, "run.json")}.");
    return result.Status == "completed" && result.CollectionErrors.Count == 0 ? 0 : 1;

    string Resolve(string file) => Path.GetFullPath(file, root);

    async Task<T> LoadAsync<T>(string file) where T : class
    {
        await using var stream = File.OpenRead(file);
        return await JsonSerializer.DeserializeAsync<T>(stream, Scenario.Json, shutdown.Token)
            ?? throw new InvalidOperationException($"Archivo vacío: {file}.");
    }

    async Task CollectAsync(Func<Task> collect)
    {
        try
        {
            await collect();
        }
        catch (Exception error)
        {
            result.CollectionErrors.Add(error.Message);
            Console.Error.WriteLine(error.Message);
        }
    }
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

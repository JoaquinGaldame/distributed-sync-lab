using System.Security.Cryptography;
using System.Text.Json;
using ExperimentRunner;
using IntegrationsCore.Source;

if (args is ["proxy", var settingsPath])
{
    await OtaProxy.RunAsync(settingsPath);
    return 0;
}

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
        lab.Prepare(scenario);
        prepared = true;
        await lab.RestoreAsync(dumps, setup.Token);
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        var endpoints = await lab.StartApisAsync(http, setup.Token);
        await using var database = await lab.ConnectDatabaseAsync(setup.Token);
        var workload = new Workload(database, http, endpoints.Pms, scenario);
        (result.Sample, result.Channels) = await workload.SelectAsync(setup.Token);
        var propertyIds = result.Sample.Select(property => property.Id).ToArray();
        lab.Configure(scenario, propertyIds, result.Channels);

        Uri? activation = null;
        if (strategy == "e1")
            await lab.BuildBatchAsync(setup.Token);
        else
        {
            result.StrategyStarted = true;
            activation = await lab.StartStrategyAsync(http, setup.Token);
        }
        var verifier = new Convergence(new PmsReader(database), http, endpoints.OtaA, endpoints.OtaB, endpoints.Proxy, scenario);
        await new Execution(lab, workload, verifier, http, endpoints.Proxy, activation, result, directory)
            .RunAsync(shutdown.Token);
    }
    catch (OperationCanceledException error)
    {
        result.Status = shutdown.IsCancellationRequested ? "cancelled"
            : result.WorkloadStartedAtUtc.HasValue ? "timed_out" : "setup_timed_out";
        result.Error = error.ToString();
    }
    catch (Exception error)
    {
        result.Status = "failed";
        result.Error = error.ToString();
    }
    finally
    {
        result.FinishedAtUtc = DateTimeOffset.UtcNow;
        if (prepared)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await CollectAsync(async () => { await lab.ComposeAsync(cleanup.Token, "stop"); });
            if (result.StrategyStarted)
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
                var traffic = await lab.ReadProxyJournalAsync(cleanup.Token);
                await File.WriteAllTextAsync(Path.Combine(directory, "traffic.jsonl"), traffic, cleanup.Token);
            });
            await CollectAsync(async () =>
            {
                var logs = await lab.ComposeAsync(cleanup.Token, "logs", "--no-color", "--timestamps");
                await File.WriteAllTextAsync(Path.Combine(directory, "compose.log"), logs, cleanup.Token);
            });
            if (result.CollectionErrors.Count == 0)
                await CollectAsync(async () => { await lab.ComposeAsync(cleanup.Token, "down", "--volumes"); });
        }
        Entry.Export(directory, result, lab.Journals);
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

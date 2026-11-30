using System.Collections;
using System.Diagnostics;
using System.Text.Json;
using Npgsql;

namespace ExperimentRunner;

internal sealed class Lab(string root, string directory, string project, string strategy)
{
    private readonly Dictionary<string, string> environment = new();
    private const string PmsService = "academic-pms";
    private const string OtaAService = "ota-a-simulator";
    private const string OtaBService = "ota-b-simulator";

    public string MainService => strategy switch { "e1" => "batch", "e2" => "worker-orchestration", _ => "event-driven" };
    public (string Service, string File)[] Journals => strategy switch
    {
        "e1" => [("batch", "batch.jsonl")],
        "e2" => [("worker-orchestration", "orchestration.jsonl")],
        _ => [("event-driven", "main.jsonl"), ("event-driven-ota-a", "ota-a.jsonl"), ("event-driven-ota-b", "ota-b.jsonl")]
    };

    public void Prepare()
    {
        File.WriteAllText(Path.Combine(directory, "compose.env"), "");
        File.WriteAllText(Path.Combine(directory, "compose.yaml"), """
            services:
              postgres:
                container_name: !reset null
                ports: !override ["127.0.0.1::5432"]
                healthcheck:
                  test: ["CMD", "pg_isready", "-h", "127.0.0.1", "-U", "postgres"]
              academic-pms:
                ports: !override ["127.0.0.1::8080"]
              ota-a-simulator:
                ports: !override ["127.0.0.1::8080"]
              ota-b-simulator:
                ports: !override ["127.0.0.1::8080"]
              worker-orchestration-rabbitmq:
                ports: !reset []
              worker-orchestration:
                ports: !override ["127.0.0.1::8080"]
              event-driven:
                ports: !override ["127.0.0.1::8080"]
            """);
    }

    public async Task<NpgsqlDataSource> RestoreAsync(string[] dumps, CancellationToken token)
    {
        await ComposeAsync(token, "up", "-d", "--wait", "postgres");
        var databases = new[] { "rental_management", "ota_a_simulator_db", "ota_b_simulator_db" };
        var owners = new[] { "rental_management_user", "ota_a_simulator_user", "ota_b_simulator_user" };
        for (var index = 0; index < databases.Length; index++)
        {
            await ComposeAsync(token, "cp", dumps[index], "postgres:/tmp/experiment.dump");
            await ComposeAsync(token, "exec", "-T", "postgres", "pg_restore", "-U", "postgres",
                "-d", databases[index], "--role=" + owners[index], "--no-owner", "--no-privileges",
                "--single-transaction", "--exit-on-error", "/tmp/experiment.dump");
        }
        await ComposeAsync(token, "exec", "-T", "postgres", "rm", "/tmp/experiment.dump");
        foreach (var (database, table) in new[] { (databases[1], "properties"), (databases[2], "listings") })
        {
            var count = await ComposeAsync(token, "exec", "-T", "postgres", "psql", "-U", "postgres", "-d",
                database, "-At", "-v", "ON_ERROR_STOP=1", "-c", $"SELECT count(*) FROM public.{table}");
            if (count.Trim() != "0")
                throw new InvalidOperationException($"El snapshot de {database} contiene alojamientos.");
        }
        var endpoint = await EndpointAsync("postgres", 5432, token);
        return NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
        {
            Host = endpoint.Host, Port = endpoint.Port, Database = databases[0],
            Username = owners[0], Password = "rental_management_password"
        }.ConnectionString);
    }

    public void Configure(Scenario scenario, string[] sample, Channel[] channels)
    {
        var settings = new Dictionary<string, object>
        {
            ["From"] = scenario.From, ["Until"] = scenario.Until, ["Sample"] = sample,
            ["OtaAChannelId"] = channels.Single(channel => channel.Code == "ota-a").Id,
            ["OtaBChannelId"] = channels.Single(channel => channel.Code == "ota-b").Id
        };
        if (strategy == "e1")
        {
            settings["RunOnce"] = false;
            settings["IntervalSeconds"] = scenario.BatchIntervalSeconds;
            settings["Scenario"] = scenario.Profile;
            settings["OtaAProfile"] = scenario.OtaAProfile;
            settings["OtaBProfile"] = scenario.OtaBProfile;
            WriteSettings("BATCH_SETTINGS_FILE", new { Batch = settings });
        }
        else
        {
            var isE2 = strategy == "e2";
            var prefix = isE2 ? "E2" : "E3";
            WriteSettings(prefix + "_MAIN_SETTINGS_FILE", new Dictionary<string, object>
            {
                [isE2 ? "Orchestration" : "Events"] = settings
            });
            WriteSettings(prefix + "_OTA_A_SETTINGS_FILE", new
            {
                Destination = new { Scenario = scenario.Profile, scenario.OtaAProfile }
            });
            WriteSettings(prefix + "_OTA_B_SETTINGS_FILE", new
            {
                Destination = new { Scenario = scenario.Profile, scenario.OtaBProfile }
            });
        }
    }

    private void WriteSettings(string variable, object settings)
    {
        var path = Path.Combine(directory, variable + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(settings, Scenario.Json));
        environment[variable] = path;
    }

    public async Task<Uri> StartApisAsync(HttpClient http, CancellationToken token)
    {
        await ComposeAsync(token, "up", "-d", PmsService, OtaAService, OtaBService);
        var pms = await EndpointAsync(PmsService, 8080, token);
        await ReadyAsync(http, new Uri(pms, "/health"), token);
        foreach (var service in new[] { OtaAService, OtaBService })
            await ReadyAsync(http, new Uri(await EndpointAsync(service, 8080, token), "/health/ready"), token);
        return pms;
    }

    public Task<string> BuildBatchAsync(CancellationToken token) => ComposeAsync(token, "build", "batch");

    public async Task<Uri?> StartStrategyAsync(HttpClient http, CancellationToken token)
    {
        string[] services = strategy == "e3" ? [MainService, "event-driven-ota-a", "event-driven-ota-b"] : [MainService];
        await ComposeAsync(token, ["up", "-d", .. services]);
        if (strategy == "e1")
            return null;
        var endpoint = await EndpointAsync(MainService, 8080, token);
        await ReadyAsync(http, new Uri(endpoint, "/health"), token);
        return endpoint;
    }

    public async Task<Entry[]> ReadJournalsAsync(CancellationToken token)
    {
        var entries = new List<Entry>();
        foreach (var (service, file) in Journals)
        {
            if (strategy == "e3" && service == MainService)
                continue;
            var path = "/app/state/" + file;
            var content = await ComposeAsync(token, "exec", "-T", service, "sh", "-c",
                "if [ -f \"$1\" ]; then cat \"$1\"; fi", "journal", path);
            entries.AddRange(Entry.Read(content));
        }
        return entries.ToArray();
    }

    private async Task<Uri> EndpointAsync(string service, int port, CancellationToken token)
    {
        var binding = await ComposeAsync(token, "port", service, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return new Uri("http://" + binding.Trim());
    }

    private static async Task ReadyAsync(HttpClient http, Uri endpoint, CancellationToken token)
    {
        while (true)
        {
            try
            {
                using var reply = await http.GetAsync(endpoint, token);
                if (reply.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
    }

    public async Task<string> ComposeAsync(CancellationToken token, params string[] args)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("docker")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = (string)entry.Key;
            if (new[] { "COMPOSE_", "BATCH_", "E2_", "E3_", "LAB_", "PMS_DB_", "OTA_A_DB_", "OTA_B_DB_" }
                .Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                start.Environment.Remove(key);
        }
        foreach (var pair in environment)
            start.Environment[pair.Key] = pair.Value;
        string[] common = ["compose", "--project-name", project, "--env-file", Path.Combine(directory, "compose.env"),
            "-f", Path.Combine(root, "compose.yaml"), "-f", Path.Combine(directory, "compose.yaml"),
            "--profile", "console", "--profile", MainService];
        foreach (var argument in common.Concat(args))
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar Docker Compose.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
        var stdout = await output;
        var stderr = await errors;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"docker compose {args[0]} terminó con {process.ExitCode}: {stderr}\n{stdout}");
        return stdout;
    }
}

using System.Text.Json;
using Batch;
using IntegrationsCore.Source;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

try
{
    var builder = Host.CreateApplicationBuilder(args);
    var settings = BatchSettings.Load(builder.Configuration);
    var connectionString = builder.Configuration.GetConnectionString("PmsDb");
    if (string.IsNullOrWhiteSpace(connectionString))
        throw new ArgumentException("Configurá ConnectionStrings:PmsDb.");

    using var host = builder.Build();
    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    var stopping = lifetime.ApplicationStopping;
    var logger = host.Services.GetRequiredService<ILogger<BatchWorker>>();
    await using var source = NpgsqlDataSource.Create(connectionString);
    using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = settings.HttpTimeout
    };
    using var journal = new BatchJournal(settings.JournalPath);
    var worker = new BatchWorker(settings, new PmsReader(source), client, journal, logger);

    await host.StartAsync();
    try
    {
        using var timer = new PeriodicTimer(settings.Interval);
        do
        {
            var converged = await worker.SweepAsync(stopping);
            if (settings.RunOnce)
                return converged ? 0 : 1;
        }
        while (await timer.WaitForNextTickAsync(stopping));
    }
    catch (OperationCanceledException) when (stopping.IsCancellationRequested)
    {
        return settings.RunOnce ? 1 : 0;
    }
    finally
    {
        await host.StopAsync();
    }
}
catch (Exception error) when (error is ArgumentException or InvalidOperationException or
                              IOException or UnauthorizedAccessException or JsonException or FormatException)
{
    Console.Error.WriteLine($"E1: {error.Message}");
    return 1;
}
return 0;

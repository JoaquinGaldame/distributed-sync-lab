using System.Text.Json;
using IntegrationsCore.Contracts;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Events;

internal enum Disposition { Pending, Acknowledged, DeadLetter }
internal sealed record Receipt(PublicationKey Publication, long Sequence, Guid Cycle, Progress Progress,
    int Attempts = 0, Disposition Status = Disposition.Pending);

internal sealed class Consumer(string channelCode, Broker broker, Destination destination, PmsOperations operations,
    ConsumerStore store, ILogger<Consumer> logger) : BackgroundService
{
    private readonly SemaphoreSlim gate = new(1);

    public static async Task RunAsync(string[] args, string channelCode, Func<IConfigurationSection, JsonHttp, Destination> configure)
    {
        var builder = Host.CreateApplicationBuilder(args);
        var settings = builder.Configuration.GetRequiredSection("Destination");
        var journalPath = settings["JournalPath"];
        if (string.IsNullOrWhiteSpace(journalPath))
            throw new ArgumentException("Configurá Destination:JournalPath.");

        builder.Services.AddSingleton<Broker>();
        builder.Services.AddSingleton(_ => new ConsumerStore(journalPath));
        builder.Services.AddKeyedSingleton<HttpClient>("ota", (_, _) =>
            JsonHttp.CreateClient(settings["SimulatorUrl"], settings.GetValue("HttpTimeoutSeconds", 10)));
        builder.Services.AddKeyedSingleton<HttpClient>("pms", (_, _) =>
            JsonHttp.CreateClient(settings["PmsBaseUrl"], settings.GetValue("PmsTimeoutSeconds", 10)));
        builder.Services.AddHostedService<Consumer>(services => new(channelCode, services.GetRequiredService<Broker>(),
            configure(settings, new(services.GetRequiredKeyedService<HttpClient>("ota"))),
            new(new(services.GetRequiredKeyedService<HttpClient>("pms"))),
            services.GetRequiredService<ConsumerStore>(), services.GetRequiredService<ILogger<Consumer>>()));
        using var host = builder.Build();
        await host.RunAsync();
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(token);
            }
            catch (Exception error) when (error is RabbitMQClientException or TimeoutException)
            {
                logger.LogWarning(error, "RabbitMQ no disponible para {Destination}. Se restablecerá el consumo.", channelCode);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }

    private async Task ConsumeAsync(CancellationToken token)
    {
        await using var connection = await broker.ConnectAsync(token);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: token);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) =>
        {
            finished.TrySetResult();
            return Task.CompletedTask;
        };
        await broker.DeclareAsync(channel, channelCode, session.Token);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: session.Token);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.UnregisteredAsync += (_, _) =>
        {
            finished.TrySetResult();
            return Task.CompletedTask;
        };
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                await gate.WaitAsync(session.Token);
                try
                {
                    await ReceiveAsync(channel, delivery, session.Token);
                }
                finally
                {
                    gate.Release();
                }
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested)
            {
                // RabbitMQ volverá a entregar el mensaje sin ACK.
            }
            catch (Exception error)
            {
                finished.TrySetException(error);
            }
        };
        try
        {
            await channel.BasicConsumeAsync(broker.Queue(channelCode), autoAck: false, consumer: consumer,
                cancellationToken: session.Token);
            await finished.Task.WaitAsync(session.Token);
        }
        finally
        {
            await session.CancelAsync();
        }
    }

    private async Task ReceiveAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken token)
    {
        var item = Decode(delivery);
        if (item is null)
        {
            store.Journal.Write(Guid.Empty, "", channelCode, null,
                new("delivery", "invalid_message", Detail: delivery.BasicProperties.MessageId));
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken: token);
            return;
        }

        var key = item.Source.Publication.Key;
        var current = store.Read(key);
        var attempt = 0;
        var operationId = item.OperationId;
        if (current is not null && (item.Sequence < current.Sequence ||
            (item.Sequence == current.Sequence && item.Cycle != current.Cycle)))
        {
            Record(new("delivery", "superseded", Detail: current.Cycle));
            await AckAsync();
            return;
        }
        if (current is not null && current.Sequence == item.Sequence && current.Status != Disposition.Pending)
        {
            Record(new("delivery", "duplicate", Detail: current.Status.ToString()));
            if (current.Status == Disposition.DeadLetter)
                await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken: token);
            else
                await AckAsync();
            return;
        }

        var receipt = current is not null && current.Sequence == item.Sequence ? current :
            new Receipt(key, item.Sequence, item.Cycle, current?.Progress ?? new(key, []));
        attempt = receipt.Attempts;
        if (attempt < broker.DeliveryLimit + 1)
        {
            attempt++;
            Save(receipt with { Attempts = attempt });
            Record(new("delivery", "attempted", Detail: new { delivery.Redelivered, item.MessageId }));
            try
            {
                var outcome = await ApplyAsync();
                Record(new("destination-result", outcome));
                if (outcome is "verified" or "inactive" or "channel_disabled")
                {
                    await FinishAsync();
                    return;
                }
            }
            catch (SupersededException error)
            {
                Record(new("destination-result", "superseded", Detail: error.OperationId));
                await FinishAsync();
                return;
            }
            catch (PmsUnavailableException error)
            {
                Record(new("destination-result", "pms_unavailable", Detail: error.Message));
            }
        }

        var retry = attempt < broker.DeliveryLimit + 1;
        Record(new("delivery", retry ? "retry_pending" : "dead_letter"));
        if (retry)
            await Task.Delay(broker.RetryDelay, token);
        else
            Save(receipt with { Status = Disposition.DeadLetter });
        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: retry, cancellationToken: token);

        async Task FinishAsync()
        {
            Save(receipt with { Status = Disposition.Acknowledged });
            await AckAsync();
        }

        async Task AckAsync() => await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken: token);

        void Save(Receipt updated)
        {
            store.Save(updated);
            receipt = updated;
        }

        void Record(Evidence evidence) =>
            store.Journal.Write(item.Cycle, key.PropertyId, channelCode, operationId, evidence, item.Sequence, attempt);

        async Task<string> ApplyAsync()
        {
            var publication = item.Source.Publication;
            if (!publication.ChannelEnabled)
                return "channel_disabled";

            var command = await operations.LatestAsync(key, token);
            if (item.FirstPublish && command is null)
            {
                await operations.RequestFirstAsync(key, Record, token);
                command = await operations.LatestAsync(key, token);
                if (command is null)
                    return "pending";
            }
            if (item.FirstPublish && command is { Sequence: 1, OperationKind: PublicationIntent.Publish })
                operationId = command.OperationId;
            if (command?.OperationId != operationId)
                throw new SupersededException(command?.OperationId);
            if (command is { Status: not ("Requested" or "Succeeded") })
                return "pms_terminal_result";

            var publishing = command is { OperationKind: PublicationIntent.Publish, Status: "Requested" };
            if (publishing && receipt.Progress.RetiredBy is not null)
            {
                if (!await ApplyPhaseAsync(Phase.Identity, useSourceId: false) ||
                    !await ApplyPhaseAsync(Phase.Lifecycle, PublicationIntent.Remove, useSourceId: false))
                    return "pending";
                SaveProgress(new(key, []));
            }

            var removing = command is { OperationKind: PublicationIntent.Remove };
            var useSourceId = command is not { OperationKind: PublicationIntent.Remove, Status: "Succeeded" };
            if (publishing && channelCode == "ota-b" && receipt.Progress.CreateKey is null)
                SaveProgress(receipt.Progress with { CreateKey = command!.OperationId });
            if (!await ApplyPhaseAsync(Phase.Identity, canCreate: publishing, useSourceId: useSourceId))
                return "pending";

            if (removing)
            {
                var removal = command!;
                if (receipt.Progress.RetiredBy != removal.OperationId)
                    SaveProgress(receipt.Progress with { RetiredBy = removal.OperationId });
                if (!await ApplyPhaseAsync(Phase.Lifecycle, PublicationIntent.Remove, useSourceId: false))
                    return "pending";
                return await CompleteAsync(removal, RemotePublicationState.Removed) ? "verified" : "pending";
            }

            if (command is null && receipt.Progress.Root is null)
            {
                await CheckCurrentAsync();
                return "inactive";
            }

            if (command is { OperationKind: PublicationIntent.Open or PublicationIntent.Close })
            {
                var state = command.OperationKind == PublicationIntent.Open
                    ? RemotePublicationState.Published : RemotePublicationState.Closed;
                if (!await ApplyPhaseAsync(Phase.Lifecycle, command.OperationKind, useSourceId: false) ||
                    !await CompleteAsync(command, state))
                    return "pending";
            }

            var contentVerified = await ApplyPhaseAsync(Phase.Content, command?.OperationKind, publishing, useSourceId: false);
            if (publishing && (!contentVerified || receipt.Progress.Root is null ||
                !await CompleteAsync(command!, RemotePublicationState.Published)))
                return "pending";

            var calendarVerified = receipt.Progress.Root is not null && await ApplyPhaseAsync(Phase.Calendar, useSourceId: false);
            await CheckCurrentAsync();
            return contentVerified && calendarVerified ? "verified" : "pending";

            async Task<Operation?> CheckLatestAsync()
            {
                var latest = await operations.LatestAsync(key, token);
                if (latest?.OperationId != operationId)
                    throw new SupersededException(latest?.OperationId);
                if (latest is { Status: not ("Requested" or "Succeeded") })
                    throw new PmsUnavailableException($"La operación del PMS terminó con estado {latest.Status}.");
                return latest;
            }

            async Task CheckCurrentAsync()
            {
                await CheckLatestAsync();
            }

            async Task<bool> ApplyPhaseAsync(Phase phase, PublicationIntent? intent = null, bool canCreate = false,
                bool useSourceId = true)
            {
                await CheckCurrentAsync();
                var snapshot = item.Source with
                {
                    Publication = publication with
                    {
                        ExternalPropertyId = useSourceId ? publication.ExternalPropertyId : receipt.Progress.Root
                    }
                };
                return await destination.ReconcileAsync(phase, snapshot, receipt.Progress, SaveProgress, Record,
                    CheckCurrentAsync, intent, canCreate, token);
            }

            async Task<bool> CompleteAsync(Operation operation, RemotePublicationState state)
            {
                var latest = await CheckLatestAsync();
                if (latest?.Status == "Succeeded")
                    return true;
                return await operations.CompleteAsync(key, operation.OperationId, state, receipt.Progress.Root, Record, token);
            }
        }

        void SaveProgress(Progress progress) => Save(receipt with { Progress = progress });
    }

    private WorkItem? Decode(BasicDeliverEventArgs delivery)
    {
        try
        {
            var item = JsonSerializer.Deserialize<WorkItem>(delivery.Body.Span, Journal.Json);
            if (item is not { Version: 1, Sequence: > 0 } || item.Cycle == Guid.Empty ||
                item.Source?.Publication is not { Key.ChannelId: > 0 } publication || publication.ChannelCode != channelCode ||
                string.IsNullOrWhiteSpace(publication.Key.PropertyId) || item.Source.Content?.PropertyId != publication.Key.PropertyId ||
                item.Source.Window is null || item.Source.Rates is null || item.Source.ReservableResources is null ||
                item.Source.Observations is null || item.OperationId == Guid.Empty || (item.FirstPublish && item.OperationId is not null) ||
                delivery.BasicProperties.MessageId != item.MessageId)
                return null;
            return item;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

internal sealed class ConsumerStore : IDisposable
{
    private readonly Dictionary<PublicationKey, Receipt> receipts = [];
    public Journal Journal { get; }

    public ConsumerStore(string path)
    {
        Journal = new(path, state =>
        {
            var receipt = state.Deserialize<Receipt>(Events.Journal.Json)!;
            receipts[receipt.Publication] = receipt;
        });
    }

    public Receipt? Read(PublicationKey key) => receipts.GetValueOrDefault(key);

    public void Save(Receipt receipt)
    {
        Journal.Save(receipt);
        receipts[receipt.Publication] = receipt;
    }

    public void Dispose() => Journal.Dispose();
}

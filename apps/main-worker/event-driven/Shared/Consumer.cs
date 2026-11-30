using System.Text.Json;
using Confluent.Kafka;
using IntegrationsCore.Contracts;

namespace Events;

internal enum Disposition { Pending, Acknowledged, DeadLetter, DeadLetterPublished }
internal sealed record Receipt(PublicationKey Publication, long Sequence, Guid Cycle, Progress Progress,
    int Attempts = 0, Disposition Status = Disposition.Pending);

internal sealed class Consumer(string channelCode, Kafka kafka, Destination destination, PmsOperations operations,
    ConsumerStore store, ILogger<Consumer> logger) : BackgroundService
{
    public static async Task RunAsync(string[] args, string channelCode, Func<IConfigurationSection, JsonHttp, Destination> configure)
    {
        var builder = Host.CreateApplicationBuilder(args);
        var settings = builder.Configuration.GetRequiredSection("Destination");
        var journalPath = settings["JournalPath"];
        if (string.IsNullOrWhiteSpace(journalPath))
            throw new ArgumentException("Configurá Destination:JournalPath.");

        builder.Services.AddSingleton<Kafka>();
        builder.Services.AddSingleton(_ => new ConsumerStore(journalPath));
        builder.Services.AddKeyedSingleton<HttpClient>("ota", (_, _) =>
            JsonHttp.CreateClient(settings["SimulatorUrl"], settings.GetValue("HttpTimeoutSeconds", 10)));
        builder.Services.AddKeyedSingleton<HttpClient>("pms", (_, _) =>
            JsonHttp.CreateClient(settings["PmsBaseUrl"], settings.GetValue("PmsTimeoutSeconds", 10)));
        builder.Services.AddHostedService<Consumer>(services => new(channelCode, services.GetRequiredService<Kafka>(),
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
            catch (Exception error) when (error is KafkaException or TimeoutException)
            {
                logger.LogWarning(error, "Se reanudará el consumo de Kafka para {Destination} desde el offset confirmado.", channelCode);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }

    private async Task ConsumeAsync(CancellationToken token)
    {
        await kafka.EnsureTopicsAsync(token);
        using var consumer = kafka.Consumer(channelCode);
        using var deadLetters = kafka.Producer();
        consumer.Subscribe(kafka.Topic);
        try
        {
            while (!token.IsCancellationRequested)
            {
                var record = consumer.Consume(token);
                if (await ReceiveAsync(deadLetters, record, token))
                    consumer.Commit(record);
                else
                {
                    await Task.Delay(kafka.RetryDelay, token);
                    consumer.Seek(record.TopicPartitionOffset);
                }
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task<bool> ReceiveAsync(IProducer<string, byte[]> deadLetters,
        ConsumeResult<string, byte[]> record, CancellationToken token)
    {
        var location = new { record.Topic, partition = record.Partition.Value, offset = record.Offset.Value };
        var item = Decode(record.Message);
        if (item is null)
        {
            store.Journal.Write(Guid.Empty, record.Message.Key ?? "", channelCode, null,
                new("delivery", "invalid_event", Detail: location));
            await PublishDeadLetterAsync("invalid_event");
            return true;
        }

        var key = item.Source.Publication.Key;
        var current = store.Read(key);
        var attempt = 0;
        var operationId = item.OperationId;
        if (current is not null && (item.Sequence < current.Sequence ||
            (item.Sequence == current.Sequence && item.Cycle != current.Cycle)))
        {
            Record(new("delivery", "superseded", Detail: current.Cycle));
            return true;
        }
        if (current is not null && current.Sequence == item.Sequence && current.Status != Disposition.Pending)
        {
            Record(new("delivery", "duplicate", Detail: new { current.Status, location }));
            if (current.Status == Disposition.DeadLetter)
            {
                await PublishDeadLetterAsync("attempts_exhausted");
                store.Save(current with { Status = Disposition.DeadLetterPublished });
            }
            return true;
        }

        var receipt = current is not null && current.Sequence == item.Sequence ? current :
            new Receipt(key, item.Sequence, item.Cycle, current?.Progress ?? new(key, []));
        attempt = receipt.Attempts;
        if (attempt < kafka.MaxAttempts)
        {
            attempt++;
            Save(receipt with { Attempts = attempt });
            Record(new("delivery", "attempted", Detail: new { location, item.MessageId }));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(kafka.AttemptTimeout);
            try
            {
                var outcome = await ApplyAsync(deadline.Token);
                Record(new("destination-result", outcome));
                if (outcome is "verified" or "inactive" or "channel_disabled")
                {
                    Save(receipt with { Status = Disposition.Acknowledged });
                    return true;
                }
            }
            catch (SupersededException error)
            {
                Record(new("destination-result", "superseded", Detail: error.OperationId));
                Save(receipt with { Status = Disposition.Acknowledged });
                return true;
            }
            catch (PmsUnavailableException error)
            {
                Record(new("destination-result", "pms_unavailable", Detail: error.Message));
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                Record(new("destination-result", "unknown", Detail: "attempt_timeout"));
            }
        }

        if (attempt < kafka.MaxAttempts)
        {
            Record(new("delivery", "retry_pending", Detail: location));
            return false;
        }

        Save(receipt with { Status = Disposition.DeadLetter });
        await PublishDeadLetterAsync("attempts_exhausted");
        Save(receipt with { Status = Disposition.DeadLetterPublished });
        Record(new("delivery", "dead_letter", Detail: location));
        return true;

        async Task PublishDeadLetterAsync(string reason)
        {
            await Kafka.ProduceAsync(deadLetters, kafka.DeadLetterTopic(channelCode),
                record.Message.Key ?? record.TopicPartitionOffset.ToString(),
                new { source = location, reason, channelCode, payload = record.Message.Value }, token);
        }

        void Save(Receipt updated)
        {
            store.Save(updated);
            receipt = updated;
        }

        void Record(Evidence evidence) =>
            store.Journal.Write(item.Cycle, key.PropertyId, channelCode, operationId, evidence, item.Sequence, attempt);

        async Task<string> ApplyAsync(CancellationToken attemptToken)
        {
            var publication = item.Source.Publication;
            if (!publication.ChannelEnabled)
                return "channel_disabled";

            var command = await operations.LatestAsync(key, attemptToken);
            if (item.FirstPublish && command is null)
            {
                await operations.RequestFirstAsync(key, Record, attemptToken);
                command = await operations.LatestAsync(key, attemptToken);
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
                var latest = await operations.LatestAsync(key, attemptToken);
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
                    CheckCurrentAsync, intent, canCreate, attemptToken);
            }

            async Task<bool> CompleteAsync(Operation operation, RemotePublicationState state)
            {
                var latest = await CheckLatestAsync();
                if (latest?.Status == "Succeeded")
                    return true;
                return await operations.CompleteAsync(key, operation.OperationId, state, receipt.Progress.Root, Record, attemptToken);
            }
        }

        void SaveProgress(Progress progress) => Save(receipt with { Progress = progress });
    }

    private WorkItem? Decode(Message<string, byte[]> message)
    {
        try
        {
            if (message.Value is null || string.IsNullOrWhiteSpace(message.Key))
                return null;
            var data = JsonSerializer.Deserialize<SynchronizationEvent>(message.Value, Journal.Json);
            if (data is not { Version: 1, Destinations.Length: 2 } || data.PropertyId != message.Key)
                return null;
            var item = data.Destinations.SingleOrDefault(destination => destination?.Source?.Publication?.ChannelCode == channelCode);
            if (item is not { Version: 1, Sequence: > 0 } || item.Cycle == Guid.Empty ||
                item.Source?.Publication is not { Key.ChannelId: > 0 } publication ||
                publication.Key.PropertyId != data.PropertyId || item.Source.Content?.PropertyId != data.PropertyId ||
                item.Source.Window is null || item.Source.Rates is null || item.Source.ReservableResources is null ||
                item.Source.Observations is null || item.OperationId == Guid.Empty ||
                (item.FirstPublish && item.OperationId is not null))
                return null;
            return item;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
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

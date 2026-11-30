using Confluent.Kafka;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using Npgsql;

namespace Events;

internal sealed class Publisher(Settings settings, DateWindow window, PmsReader reader,
    DispatchStore store, Kafka kafka, ILogger<Publisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await kafka.EnsureTopicsAsync(token);
                using var producer = kafka.Producer();
                while (!token.IsCancellationRequested)
                {
                    foreach (var dispatch in store.Pending())
                        await SendAsync(producer, dispatch, token);
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                }
            }
            catch (Exception error) when (error is KafkaException or TimeoutException)
            {
                logger.LogWarning(error, "Kafka no disponible para publicar en E3. El despacho queda pendiente.");
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }
    }

    private async Task SendAsync(IProducer<string, byte[]> producer, Dispatch dispatch, CancellationToken token)
    {
        if (!store.IsCurrent(dispatch))
            return;
        var items = dispatch.Remaining;
        if (items is not { Length: 2 })
        {
            try
            {
                items = await CaptureAsync(dispatch, token);
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException)
            {
                token.ThrowIfCancellationRequested();
                store.Write(dispatch, new("source", "pms_read_failed", Detail: error.Message));
                return;
            }
            if (items is null || !store.Update(dispatch = dispatch with { Remaining = items }))
                return;
        }

        if (!store.IsCurrent(dispatch))
            return;
        store.Write(dispatch, new("publish", "attempted", Detail: kafka.Topic));
        try
        {
            var result = await Kafka.ProduceAsync(producer, kafka.Topic, dispatch.PropertyId,
                new SynchronizationEvent(1, dispatch.PropertyId, items), token);
            store.Write(dispatch, new("publish", "confirmed",
                Detail: new { result.Topic, partition = result.Partition.Value, offset = result.Offset.Value }));
            store.Update(dispatch with { Remaining = [] });
        }
        catch (ProduceException<string, byte[]> error) when (!error.Error.IsFatal && !error.Error.IsRetriable)
        {
            store.Write(dispatch, new("publish", "unconfirmed", Detail: error.Error.Reason));
        }
        catch (Exception error) when (error is KafkaException or TimeoutException)
        {
            store.Write(dispatch, new("publish", "unconfirmed", Detail: error.Message));
            throw;
        }
    }

    private async Task<WorkItem[]?> CaptureAsync(Dispatch dispatch, CancellationToken token)
    {
        var a = await reader.ReadLatestPublicationCommandAsync(new(dispatch.PropertyId, settings.OtaAChannelId), token);
        var b = await reader.ReadLatestPublicationCommandAsync(new(dispatch.PropertyId, settings.OtaBChannelId), token);
        var result = await reader.ReadCalendarAsync(dispatch.PropertyId, settings.OtaAChannelId, settings.OtaBChannelId, window, token);
        if (result.Value is not { } snapshots)
        {
            store.Write(dispatch, new("source", "projection_rejected", Detail: result.Issue));
            return null;
        }

        var bootstrapA = NeedsFirstPublish(snapshots.OtaA.Publication, a);
        var bootstrapB = NeedsFirstPublish(snapshots.OtaB.Publication, b);
        // Cada destino puede avanzar aunque el alta inicial del otro no llegue al PMS.
        // El consumidor confirma la intención vigente y puede solicitar este primer Publish.
        store.Write(dispatch, new("source", "captured", Detail: new { snapshots.OtaA.Content.Version, window }));
        return
        [
            new(1, dispatch.Cycle, dispatch.Sequence, snapshots.OtaA, a?.OperationId, bootstrapA),
            new(1, dispatch.Cycle, dispatch.Sequence, snapshots.OtaB, b?.OperationId, bootstrapB)
        ];
    }

    private static bool NeedsFirstPublish(PmsPublication publication, PmsPublicationCommand? command) =>
        publication.ChannelEnabled && command is null &&
        publication.ExternalPropertyId is null && publication.DesiredPublished != false;
}

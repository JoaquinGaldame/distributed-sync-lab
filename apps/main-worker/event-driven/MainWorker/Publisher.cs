using System.Text.Json;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Events;

internal sealed class Publisher(Settings settings, DateWindow window, PmsReader reader,
    DispatchStore store, Broker broker, ILogger<Publisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var connection = await broker.ConnectAsync(token);
                var confirms = new CreateChannelOptions(publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true);
                await using var channel = await connection.CreateChannelAsync(confirms, token);
                await broker.DeclareAsync(channel, "ota-a", token);
                await broker.DeclareAsync(channel, "ota-b", token);
                while (channel.IsOpen && !token.IsCancellationRequested)
                {
                    foreach (var dispatch in store.Pending())
                        await SendAsync(channel, dispatch, token);
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                }
            }
            catch (Exception error) when (error is RabbitMQClientException or TimeoutException)
            {
                logger.LogWarning(error, "RabbitMQ no disponible para publicar en E3. El despacho queda pendiente.");
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }
    }

    private async Task SendAsync(IChannel channel, Dispatch dispatch, CancellationToken token)
    {
        if (!store.IsCurrent(dispatch))
            return;
        var items = dispatch.Remaining;
        if (items is null)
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

        var remaining = items;
        foreach (var item in items)
        {
            if (!store.IsCurrent(dispatch))
                return;
            var queue = broker.Queue(item.Source.Publication.ChannelCode);
            var properties = new BasicProperties
            {
                Persistent = true, ContentType = "application/json", MessageId = item.MessageId,
                CorrelationId = item.Cycle.ToString("D"), Type = "e3.reconcile.v1"
            };
            var body = JsonSerializer.SerializeToUtf8Bytes(item, Journal.Json);
            store.Write(dispatch, new("publish", "attempted", Detail: queue), item);
            try
            {
                using var confirmation = CancellationTokenSource.CreateLinkedTokenSource(token);
                confirmation.CancelAfter(TimeSpan.FromSeconds(15));
                await channel.BasicPublishAsync("", queue, mandatory: true, basicProperties: properties, body: body,
                    cancellationToken: confirmation.Token);
            }
            catch (PublishException error) when (channel.IsOpen)
            {
                store.Write(dispatch, new("publish", error.IsReturn ? "unroutable" : "rejected", Detail: error.Message), item);
                continue;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                store.Write(dispatch, new("publish", "unknown", Detail: "confirmation_timeout"), item);
                throw new TimeoutException("Venció el plazo de confirmación del mensaje.");
            }
            catch (Exception error) when (error is RabbitMQClientException or TimeoutException)
            {
                store.Write(dispatch, new("publish", "unconfirmed", Detail: error.Message), item);
                throw;
            }
            store.Write(dispatch, new("publish", "confirmed", Detail: queue), item);
            remaining = remaining.Where(pending => pending != item).ToArray();
            if (!store.Update(dispatch = dispatch with { Remaining = remaining }))
                return;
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

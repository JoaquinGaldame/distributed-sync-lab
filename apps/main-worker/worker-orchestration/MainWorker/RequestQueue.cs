using System.Text.Json;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Orchestration;

internal sealed class RequestQueue
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConnectionFactory factory;
    public string Name { get; }
    public int MaxAttempts { get; }
    public TimeSpan RetryDelay { get; }

    public RequestQueue(IConfiguration configuration)
    {
        var section = configuration.GetRequiredSection("RabbitMq");
        if (!Uri.TryCreate(section["Uri"], UriKind.Absolute, out var uri) || uri.Scheme is not ("amqp" or "amqps"))
            throw new ArgumentException("Configurá RabbitMq:Uri con un origen AMQP.");
        Name = section["Queue"] ?? "sync.e2.requests";
        MaxAttempts = section.GetValue("MaxAttempts", 5);
        var retry = section.GetValue("RetryDelaySeconds", 2);
        if (Name.Length is < 1 or > 120 || Name.StartsWith("amq.", StringComparison.Ordinal) ||
            Name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')) ||
            MaxAttempts is < 1 or > 100 || retry is < 0 or > 60)
            throw new ArgumentException("Configurá el nombre de la cola y los límites de reintento de RabbitMQ.");
        RetryDelay = TimeSpan.FromSeconds(retry);
        factory = new() { Uri = uri, AutomaticRecoveryEnabled = false };
    }

    public Task<IConnection> ConnectAsync(CancellationToken token) => factory.CreateConnectionAsync(cancellationToken: token);

    public async Task DeclareAsync(IChannel channel, CancellationToken token)
    {
        await channel.QueueDeclareAsync(Name + ".dead", durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: token);
        await channel.QueueDeclareAsync(Name, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-single-active-consumer"] = true,
                ["x-delivery-limit"] = MaxAttempts,
                ["x-overflow"] = "reject-publish",
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = Name + ".dead",
                ["x-dead-letter-strategy"] = "at-least-once"
            }, cancellationToken: token);
    }

    public async Task PublishAsync(Activation activation, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await using var connection = await ConnectAsync(deadline.Token);
            await using var channel = await connection.CreateChannelAsync(
                new(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), deadline.Token);
            await DeclareAsync(channel, deadline.Token);
            var properties = new BasicProperties
            {
                Persistent = true, ContentType = "application/json", MessageId = activation.RequestId.ToString("D"),
                Type = "e2.synchronize.v1"
            };
            await channel.BasicPublishAsync("", Name, mandatory: true, basicProperties: properties,
                body: JsonSerializer.SerializeToUtf8Bytes(activation, Json), cancellationToken: deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Venció el plazo para confirmar el pedido.");
        }
    }
}

internal sealed class RequestConsumer(RequestQueue queue, Settings settings, Journal journal,
    Coordinator coordinator, ILogger<RequestConsumer> logger) : BackgroundService
{
    private readonly SemaphoreSlim gate = new(1);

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
                logger.LogWarning(error, "Se restablecerá el consumo de RabbitMQ.");
            }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }

    private async Task ConsumeAsync(CancellationToken token)
    {
        await using var connection = await queue.ConnectAsync(token);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: token);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) =>
        {
            finished.TrySetResult();
            return Task.CompletedTask;
        };
        await queue.DeclareAsync(channel, session.Token);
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
                // El pedido sin ACK queda disponible para otra entrega.
            }
            catch (Exception error)
            {
                finished.TrySetException(error);
            }
        };
        try
        {
            await channel.BasicConsumeAsync(queue.Name, autoAck: false, consumer: consumer, cancellationToken: session.Token);
            await finished.Task.WaitAsync(session.Token);
        }
        finally
        {
            await session.CancelAsync();
        }
    }

    private async Task ReceiveAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken token)
    {
        var activation = Decode(delivery);
        if (activation is null || !journal.Register(activation))
        {
            journal.Write(activation?.RequestId ?? Guid.Empty, "", null, null,
                new("delivery", "invalid_request", Detail: delivery.BasicProperties.MessageId));
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken: token);
            return;
        }

        var id = activation.RequestId;
        if (!journal.Pending().Any(item => item.Value == id))
        {
            Record("duplicate_or_superseded");
            await AckAsync();
            return;
        }

        var attempt = journal.BeginAttempt(id, queue.MaxAttempts);
        if (attempt is not null)
        {
            Record("attempted", new { attempt, delivery.Redelivered });
            if (await coordinator.SyncAsync(id, token))
            {
                Record("verified");
                await AckAsync();
                return;
            }
        }

        var retry = attempt.HasValue && attempt.Value < queue.MaxAttempts;
        Record(retry ? "retry_pending" : "dead_letter", attempt);
        if (retry)
            await Task.Delay(queue.RetryDelay, token);
        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: retry, cancellationToken: token);

        void Record(string outcome, object? detail = null) =>
            journal.Write(id, "", null, null, new("delivery", outcome, Detail: detail));

        async Task AckAsync() =>
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken: token);
    }

    private Activation? Decode(BasicDeliverEventArgs delivery)
    {
        try
        {
            var activation = JsonSerializer.Deserialize<Activation>(delivery.Body.Span, RequestQueue.Json);
            return activation is { PropertyIds: not null } && activation.RequestId != Guid.Empty &&
                settings.ValidSample(activation.PropertyIds) ? activation : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

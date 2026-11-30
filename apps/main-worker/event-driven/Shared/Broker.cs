using RabbitMQ.Client;

namespace Events;

internal sealed class Broker
{
    private readonly ConnectionFactory factory;
    public int DeliveryLimit { get; }
    public TimeSpan RetryDelay { get; }

    public Broker(IConfiguration configuration)
    {
        var section = configuration.GetRequiredSection("RabbitMq");
        if (!Uri.TryCreate(section["Uri"], UriKind.Absolute, out var uri) || uri.Scheme is not ("amqp" or "amqps"))
            throw new ArgumentException("Configurá RabbitMq:Uri con un origen AMQP.");
        var prefix = section["QueuePrefix"] ?? "sync.e3";
        if (prefix.Length is < 1 or > 100 || prefix.Any(character =>
            !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')))
            throw new ArgumentException("RabbitMq:QueuePrefix admite letras ASCII, dígitos, puntos, guiones y guiones bajos.");
        Prefix = prefix;
        DeliveryLimit = section.GetValue("DeliveryLimit", 4);
        var seconds = section.GetValue("RetryDelaySeconds", 2);
        if (DeliveryLimit is < 1 or > 100 || seconds is < 0 or > 60)
            throw new ArgumentException("Configurá DeliveryLimit (1 a 100) y RetryDelaySeconds (0 a 60).");
        RetryDelay = TimeSpan.FromSeconds(seconds);
        factory = new() { Uri = uri, AutomaticRecoveryEnabled = false };
    }

    private string Prefix { get; }
    public string Queue(string destination) => $"{Prefix}.{destination}";

    public Task<IConnection> ConnectAsync(CancellationToken token) => factory.CreateConnectionAsync(cancellationToken: token);

    public async Task DeclareAsync(IChannel channel, string destination, CancellationToken token)
    {
        var queue = Queue(destination);
        await channel.QueueDeclareAsync(queue + ".dead", durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: token);
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-single-active-consumer"] = true,
                ["x-delivery-limit"] = DeliveryLimit,
                ["x-overflow"] = "reject-publish",
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = queue + ".dead",
                ["x-dead-letter-strategy"] = "at-least-once"
            }, cancellationToken: token);
    }
}

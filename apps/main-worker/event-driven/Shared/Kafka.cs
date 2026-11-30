using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;

namespace Events;

internal sealed class Kafka
{
    private readonly string bootstrapServers;
    private readonly string groupPrefix;
    private readonly int partitions;
    public string Topic { get; }
    public int MaxAttempts { get; }
    public TimeSpan RetryDelay { get; }
    public TimeSpan AttemptTimeout { get; }

    public Kafka(IConfiguration configuration)
    {
        var section = configuration.GetRequiredSection("Kafka");
        bootstrapServers = section["BootstrapServers"] ?? "";
        Topic = section["Topic"] ?? "sync.e3.properties";
        groupPrefix = section["GroupPrefix"] ?? "sync.e3";
        partitions = section.GetValue("Partitions", 3);
        MaxAttempts = section.GetValue("MaxAttempts", 5);
        var retry = section.GetValue("RetryDelaySeconds", 2);
        var timeout = section.GetValue("AttemptTimeoutSeconds", 180);
        if (string.IsNullOrWhiteSpace(bootstrapServers) || !ValidName(Topic) || !ValidName(groupPrefix) ||
            partitions is < 1 or > 32 || MaxAttempts is < 1 or > 100 || retry is < 0 or > 30 || timeout is < 1 or > 240)
            throw new ArgumentException("Configurá servidores, topic, grupos y límites de procesamiento de Kafka.");
        RetryDelay = TimeSpan.FromSeconds(retry);
        AttemptTimeout = TimeSpan.FromSeconds(timeout);
    }

    public string DeadLetterTopic(string destination) => $"{Topic}.{destination}.dead";
    private string Group(string destination) => $"{groupPrefix}.{destination}";

    public IProducer<string, byte[]> Producer() =>
        new ProducerBuilder<string, byte[]>(new ProducerConfig
        {
            BootstrapServers = bootstrapServers, Acks = Acks.All, EnableIdempotence = true,
            MessageTimeoutMs = 15000, AllowAutoCreateTopics = false
        }).Build();

    public IConsumer<string, byte[]> Consumer(string destination) =>
        new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = bootstrapServers, GroupId = Group(destination), AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false, EnableAutoOffsetStore = false, AllowAutoCreateTopics = false,
            MaxPollIntervalMs = 300000
        }).Build();

    public async Task EnsureTopicsAsync(CancellationToken token)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrapServers }).Build();
        try
        {
            await admin.CreateTopicsAsync(
            [
                Specification(Topic, partitions),
                Specification(DeadLetterTopic("ota-a"), 1),
                Specification(DeadLetterTopic("ota-b"), 1)
            ], new CreateTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(10) }).WaitAsync(token);
        }
        catch (CreateTopicsException error) when (error.Results.All(result =>
            result.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
        }

        static TopicSpecification Specification(string name, int count) =>
            new() { Name = name, NumPartitions = count, ReplicationFactor = 1 };
    }

    public static async Task<DeliveryResult<string, byte[]>> ProduceAsync<T>(IProducer<string, byte[]> producer,
        string topic, string key, T value, CancellationToken token)
    {
        var report = await producer.ProduceAsync(topic, new()
        {
            Key = key, Value = JsonSerializer.SerializeToUtf8Bytes(value, Journal.Json)
        }, token);
        if (report.Status != PersistenceStatus.Persisted)
            throw new TimeoutException("Kafka no confirmó la persistencia del registro.");
        return report;
    }

    private static bool ValidName(string value) => value.Length is > 0 and <= 150 &&
        value is not ("." or "..") && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');
}

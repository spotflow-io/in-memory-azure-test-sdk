using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;

using Spotflow.InMemory.Azure.EventHubs.Internals;

namespace Spotflow.InMemory.Azure.EventHubs.Resources;

public class InMemoryEventHubNamespace
{
    private readonly ConcurrentDictionary<string, InMemoryEventHub> _eventHubs = new();

    public InMemoryEventHubNamespace(string name, InMemoryEventHubProvider provider)
    {
        FullyQualifiedNamespace = $"{name}.{provider.HostnameSuffix.TrimStart('.')}";
        Name = name;
        Provider = provider;
    }

    public string FullyQualifiedNamespace { get; }
    public string Name { get; }

    public InMemoryEventHubProvider Provider { get; }

    public string GetConnectionString() => EventHubConnectionStringUtils.ForNamespace(this);

    /// <summary>
    /// Creates a producer for an event hub in this namespace.
    /// </summary>
    public InMemoryEventHubProducerClient CreateProducerClient(string eventHubName)
        => InMemoryEventHubProducerClient.FromNamespace(this, eventHubName);

    /// <summary>
    /// Creates a receiver that reads from the specified position in an event hub partition.
    /// </summary>
    public InMemoryPartitionReceiver CreatePartitionReceiver(
        string eventHubName,
        string partitionId,
        EventPosition startingPosition)
        => CreatePartitionReceiver(InMemoryEventHub.DefaultConsumerGroupName, eventHubName, partitionId, startingPosition);

    /// <summary>
    /// Creates a receiver that reads from the specified position in an event hub partition for the given consumer group.
    /// </summary>
    public InMemoryPartitionReceiver CreatePartitionReceiver(
        string consumerGroup,
        string eventHubName,
        string partitionId,
        EventPosition startingPosition)
        => InMemoryPartitionReceiver.FromNamespace(consumerGroup, partitionId, startingPosition, this, eventHubName);

    /// <summary>
    /// Creates a consumer for an event hub in this namespace.
    /// </summary>
    public InMemoryEventHubConsumerClient CreateConsumerClient(string eventHubName)
        => CreateConsumerClient(InMemoryEventHub.DefaultConsumerGroupName, eventHubName);

    /// <summary>
    /// Creates a consumer for the given consumer group of an event hub in this namespace.
    /// </summary>
    public InMemoryEventHubConsumerClient CreateConsumerClient(string consumerGroup, string eventHubName)
        => InMemoryEventHubConsumerClient.FromNamespace(consumerGroup, this, eventHubName);

    public InMemoryEventHub AddEventHub(string eventHubName, int numberOfPartitions, InMemoryPartitionInitialState? partitionInitialState = null)
    {
        if (numberOfPartitions <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(numberOfPartitions), numberOfPartitions, "Number of partitions must be greater than 0.");
        }

        var partitionIds = Enumerable.Range(0, numberOfPartitions).Select(id => id.ToString()).ToArray();
        var properties = EventHubsModelFactory.EventHubProperties(eventHubName, DateTimeOffset.UtcNow, partitionIds);

        var options = new InMemoryEventHubOptions();


        var eventHub = new InMemoryEventHub(eventHubName, properties, partitionInitialState, this);

        if (!_eventHubs.TryAdd(eventHubName, eventHub))
        {
            throw new InvalidOperationException($"Event Hub '{eventHubName}' already exists in namespace '{Name}'.");
        }

        return eventHub;

    }

    public InMemoryEventHub GetEventHub(string eventHubName)
    {
        if (!TryGetEventHub(eventHubName, out var eh))
        {
            throw new InvalidOperationException($"Event Hub '{eventHubName}' not found in namespace '{Name}'.");
        }

        return eh;
    }

    public override string ToString() => $"{Name} ({FullyQualifiedNamespace})";

    public bool TryGetEventHub(string eventHubName, [NotNullWhen(true)] out InMemoryEventHub? eventHub)
    {
        return _eventHubs.TryGetValue(eventHubName, out eventHub);
    }
}

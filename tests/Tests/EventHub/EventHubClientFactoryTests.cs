using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;
using Azure.Messaging.EventHubs.Producer;

using Spotflow.InMemory.Azure.EventHubs;
using Spotflow.InMemory.Azure.EventHubs.Resources;

namespace Tests.EventHub;

[TestClass]
public class EventHubClientFactoryTests
{
    [TestMethod]
    public async Task Producers_Should_Send_To_The_Selected_Hub()
    {
        var provider = new InMemoryEventHubProvider();
        provider.AddNamespace().AddEventHub("orders", 1);
        var ns = provider.AddNamespace();
        var hub = ns.AddEventHub("orders", 1);

        await using var fromProvider = provider.CreateProducerClient(ns.Name, hub.Name);
        await using var fromNamespace = ns.CreateProducerClient(hub.Name);
        await using var fromHub = hub.CreateProducerClient();
        await using var receiver = hub.CreatePartitionReceiver("0", EventPosition.Earliest);

        await fromProvider.SendAsync([new EventData("first")]);
        await fromNamespace.SendAsync([new EventData("second")]);
        await fromHub.SendAsync([new EventData("third")]);

        var events = await receiver.ReceiveBatchAsync(3, TimeSpan.Zero);
        events.Select(e => e.EventBody.ToString()).Should().Equal("first", "second", "third");
        receiver.ConsumerGroup.Should().Be(InMemoryEventHub.DefaultConsumerGroupName);
    }

    [TestMethod]
    public async Task Receivers_Should_Read_The_Selected_Partition_From_The_Requested_Position()
    {
        var provider = new InMemoryEventHubProvider();
        var ns = provider.AddNamespace();
        var hub = ns.AddEventHub("orders", 2).AddConsumerGroup("readers");
        var start = EventPosition.FromSequenceNumber(1, isInclusive: true);

        await using var producer = hub.CreateProducerClient();
        await producer.SendAsync([new EventData("first"), new EventData("second")], new SendEventOptions { PartitionId = "1" });

        await using var fromProviderDefault = provider.CreatePartitionReceiver("1", start, ns.Name, hub.Name);
        await using var fromProvider = provider.CreatePartitionReceiver("readers", "1", start, ns.Name, hub.Name);
        await using var fromNamespaceDefault = ns.CreatePartitionReceiver("1", start, hub.Name);
        await using var fromNamespace = ns.CreatePartitionReceiver("readers", "1", start, hub.Name);
        await using var fromHubDefault = hub.CreatePartitionReceiver("1", start);
        await using var fromHub = hub.CreatePartitionReceiver("readers", "1", start);

        fromProviderDefault.ConsumerGroup.Should().Be(InMemoryEventHub.DefaultConsumerGroupName);
        fromNamespaceDefault.ConsumerGroup.Should().Be(InMemoryEventHub.DefaultConsumerGroupName);
        fromHubDefault.ConsumerGroup.Should().Be(InMemoryEventHub.DefaultConsumerGroupName);

        foreach (var receiver in new[] { fromProvider, fromNamespace, fromHub })
        {
            receiver.ConsumerGroup.Should().Be("readers");
            var events = await receiver.ReceiveBatchAsync(2, TimeSpan.Zero);
            events.Should().ContainSingle().Which.EventBody.ToString().Should().Be("second");
        }
    }

    [TestMethod]
    public async Task Consumers_Should_Use_The_Selected_Hub_And_Consumer_Group()
    {
        var provider = new InMemoryEventHubProvider();
        var ns = provider.AddNamespace();
        var hub = ns.AddEventHub("orders", 2).AddConsumerGroup("readers");

        await using var fromProviderDefault = provider.CreateConsumerClient(ns.Name, hub.Name);
        await using var fromProvider = provider.CreateConsumerClient("readers", ns.Name, hub.Name);
        await using var fromNamespaceDefault = ns.CreateConsumerClient(hub.Name);
        await using var fromNamespace = ns.CreateConsumerClient("readers", hub.Name);
        await using var fromHubDefault = hub.CreateConsumerClient();
        await using var fromHub = hub.CreateConsumerClient("readers");

        fromProviderDefault.ConsumerGroup.Should().Be(InMemoryEventHub.DefaultConsumerGroupName);
        fromNamespaceDefault.ConsumerGroup.Should().Be(InMemoryEventHub.DefaultConsumerGroupName);
        fromHubDefault.ConsumerGroup.Should().Be(InMemoryEventHub.DefaultConsumerGroupName);
        fromProvider.ConsumerGroup.Should().Be("readers");
        fromNamespace.ConsumerGroup.Should().Be("readers");
        fromHub.ConsumerGroup.Should().Be("readers");

        foreach (var consumer in new[] { fromProviderDefault, fromProvider, fromNamespaceDefault, fromNamespace, fromHubDefault, fromHub })
        {
            (await consumer.GetEventHubPropertiesAsync()).Should().BeSameAs(hub.Properties);
        }
    }
}

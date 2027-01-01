using Azure.Messaging.ServiceBus;

using Spotflow.InMemory.Azure.ServiceBus;

namespace Tests.ServiceBus;

[TestClass]

public class ServiceBusClientTests
{
    [TestMethod]
    public async Task Client_Factories_Should_Use_The_Selected_Namespace_And_Options()
    {
        var provider = new InMemoryServiceBusProvider();
        var ns = provider.AddNamespace();
        var options = new ServiceBusClientOptions { Identifier = "test-client" };

        await using var fromProvider = provider.CreateServiceBusClient(ns.Name, options);
        await using var fromNamespace = ns.CreateServiceBusClient(options);

        fromProvider.Provider.Should().BeSameAs(provider);
        fromNamespace.Provider.Should().BeSameAs(provider);
        fromProvider.FullyQualifiedNamespace.Should().Be(ns.FullyQualifiedNamespace);
        fromNamespace.FullyQualifiedNamespace.Should().Be(ns.FullyQualifiedNamespace);
        fromProvider.Identifier.Should().Be(options.Identifier);
        fromNamespace.Identifier.Should().Be(options.Identifier);

        provider.AddNamespace();
        fromProvider.FullyQualifiedNamespace.Should().Be(ns.FullyQualifiedNamespace);

        Action createWithUnknownName = () => provider.CreateServiceBusClient("non-existent");
        createWithUnknownName.Should().Throw<InvalidOperationException>().WithMessage("Service bus namespace 'non-existent' not found.");
    }

    [TestMethod]
    public async Task Senders_And_Receivers_Should_Share_The_Selected_Queue()
    {
        var provider = new InMemoryServiceBusProvider();
        var ns = provider.AddNamespace();
        var queue = ns.AddQueue("orders");
        provider.AddNamespace().AddQueue("orders");

        await using var providerSender = provider.CreateServiceBusSender(ns.Name, queue.QueueName);
        await using var namespaceSender = ns.CreateServiceBusSender(queue.QueueName);
        await using var queueSender = queue.CreateServiceBusSender();
        await using var providerReceiver = provider.CreateServiceBusReceiver(ns.Name, queue.QueueName);
        await using var namespaceReceiver = ns.CreateServiceBusReceiver(queue.QueueName);
        await using var queueReceiver = queue.CreateServiceBusReceiver();

        await providerSender.SendMessageAsync(new ServiceBusMessage("first"));
        await namespaceSender.SendMessageAsync(new ServiceBusMessage("second"));
        await queueSender.SendMessageAsync(new ServiceBusMessage("third"));

        queue.ActiveMessageCount.Should().Be(3);
        var queueMessage = await queueReceiver.ReceiveMessageAsync(TimeSpan.FromSeconds(1));
        (queueMessage?.Body.ToString()).Should().Be("first");
        var providerMessage = await providerReceiver.ReceiveMessageAsync(TimeSpan.FromSeconds(1));
        (providerMessage?.Body.ToString()).Should().Be("second");
        var namespaceMessage = await namespaceReceiver.ReceiveMessageAsync(TimeSpan.FromSeconds(1));
        (namespaceMessage?.Body.ToString()).Should().Be("third");
    }

    [TestMethod]
    public async Task Topic_Sender_Should_Deliver_To_Each_Selected_Subscription()
    {
        var provider = new InMemoryServiceBusProvider();
        var ns = provider.AddNamespace();
        var topic = ns.AddTopic("orders");
        var first = topic.AddSubscription("first");
        var second = topic.AddSubscription("second");
        var third = topic.AddSubscription("third");

        await using var sender = topic.CreateServiceBusSender();
        await using var fromProvider = provider.CreateServiceBusReceiver(ns.Name, topic.TopicName, first.SubscriptionName);
        await using var fromNamespace = ns.CreateServiceBusReceiver(topic.TopicName, second.SubscriptionName);
        await using var fromSubscription = third.CreateServiceBusReceiver();

        await sender.SendMessageAsync(new ServiceBusMessage("order"));

        fromProvider.EntityPath.Should().Be(first.EntityPath);
        fromNamespace.EntityPath.Should().Be(second.EntityPath);
        fromSubscription.EntityPath.Should().Be(third.EntityPath);
        var providerMessage = await fromProvider.ReceiveMessageAsync(TimeSpan.FromSeconds(1));
        (providerMessage?.Body.ToString()).Should().Be("order");
        var namespaceMessage = await fromNamespace.ReceiveMessageAsync(TimeSpan.FromSeconds(1));
        (namespaceMessage?.Body.ToString()).Should().Be("order");
        var subscriptionMessage = await fromSubscription.ReceiveMessageAsync(TimeSpan.FromSeconds(1));
        (subscriptionMessage?.Body.ToString()).Should().Be("order");
    }

    [TestMethod]
    public async Task Constructor_With_Connection_String_Should_Succeed()
    {
        var serviceBusProvider = new InMemoryServiceBusProvider();
        var queue = serviceBusProvider.AddNamespace().AddQueue("my-queue");

        await using var client = new InMemoryServiceBusClient(queue.Namespace.GetConnectionString(), serviceBusProvider);

        client.FullyQualifiedNamespace.Should().Be(queue.Namespace.FullyQualifiedNamespace);
        client.IsClosed.Should().BeFalse();
        client.TransportType.Should().Be(ServiceBusTransportType.AmqpTcp);
        client.Identifier.Should().NotBeNullOrWhiteSpace();
    }

    [TestMethod]
    public async Task Identifier_Can_Be_Provided_Explicitly()
    {
        var serviceBusProvider = new InMemoryServiceBusProvider();
        var queue = serviceBusProvider.AddNamespace().AddQueue("my-queue");
        var options = new ServiceBusClientOptions
        {
            Identifier = "some-identifier",
        };

        await using var client = new InMemoryServiceBusClient(queue.Namespace.GetConnectionString(), options, serviceBusProvider);

        client.Identifier.Should().Be("some-identifier");
    }

    [TestMethod]
    public async Task Identifier_Is_Generated_From_Namespace()
    {
        var serviceBusProvider = new InMemoryServiceBusProvider();
        var queue = serviceBusProvider.AddNamespace().AddQueue("my-queue");

        await using var client = new InMemoryServiceBusClient(queue.Namespace.GetConnectionString(), serviceBusProvider);

        client.Identifier.Should().StartWith($"{client.FullyQualifiedNamespace}-");
        client.Identifier.Should().MatchRegex(ServiceBusClientIdentifierRegex.IdentifierRegex());
    }
}

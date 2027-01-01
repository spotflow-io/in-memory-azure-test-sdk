using System.Diagnostics.CodeAnalysis;

using Azure.Messaging.ServiceBus;

using Spotflow.InMemory.Azure.ServiceBus.Internals;

namespace Spotflow.InMemory.Azure.ServiceBus.Resources;

public class InMemoryServiceBusSubscription : InMemoryServiceBusEntity, IConsumableEntity
{
    public InMemoryServiceBusSubscription(string subscriptionName, InMemoryServiceBusSubscriptionOptions options, InMemoryServiceBusTopic parentTopic) : base(parentTopic.Namespace)
    {
        SubscriptionName = subscriptionName;
        Topic = parentTopic;
        EnableSessions = options.EnableSessions;
        LockTime = options.LockTime ?? DefaultLockTime;
        Filter = options.Filter;
        EntityPath = FormatEntityPath(parentTopic.TopicName, subscriptionName);

        Engine = EnableSessions switch
        {
            true => new SessionEngine(this),
            false => new SessionlessEngine(this)
        };
    }

    public string SubscriptionName { get; }
    public string TopicName => Topic.TopicName;
    public InMemoryServiceBusTopic Topic { get; }

    public override string EntityPath { get; }

    public long ActiveMessageCount => Engine.ActiveMessageCount;
    public long MessageCount => Engine.MessageCount;

    public bool EnableSessions { get; }

    public TimeSpan LockTime { get; }

    public Func<ServiceBusMessage, bool>? Filter { get; }

    /// <summary>
    /// Creates a receiver for this subscription.
    /// </summary>
    public InMemoryServiceBusReceiver CreateServiceBusReceiver(ServiceBusClientOptions? options = null)
        => Namespace.CreateServiceBusReceiver(TopicName, SubscriptionName, options);

    internal IMessagingEngine Engine { get; }

    IMessagingEngine IConsumableEntity.Engine => Engine;

    public static string FormatEntityPath(string topicName, string subscriptionName) => $"{topicName}/subscriptions/{subscriptionName}";

    internal override bool TryAddMessage(ServiceBusMessage message, [NotNullWhen(false)] out AddMessageError? error)
    {
        if (!MatchesFilter(message))
        {
            error = null;
            return true;
        }

        return Engine.TryAddMessage(message, out error);
    }

    internal override bool TryAddMessages(IReadOnlyList<ServiceBusMessage> messages, [NotNullWhen(false)] out AddMessageError? error)
    {
        var matchingMessages = messages.Where(MatchesFilter).ToList();

        if (matchingMessages.Count == 0)
        {
            error = null;
            return true;
        }

        return Engine.TryAddMessages(matchingMessages, out error);
    }

    private bool MatchesFilter(ServiceBusMessage message) => Filter is null || Filter(message);
}



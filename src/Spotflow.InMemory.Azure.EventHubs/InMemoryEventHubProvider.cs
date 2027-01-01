using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using Azure.Messaging.EventHubs.Consumer;

using Spotflow.InMemory.Azure.EventHubs.Hooks;
using Spotflow.InMemory.Azure.EventHubs.Hooks.Contexts;
using Spotflow.InMemory.Azure.EventHubs.Hooks.Internals;
using Spotflow.InMemory.Azure.EventHubs.Resources;
using Spotflow.InMemory.Azure.Hooks;
using Spotflow.InMemory.Azure.Hooks.Internals;

namespace Spotflow.InMemory.Azure.EventHubs;

public class InMemoryEventHubProvider(string? hostnameSuffix = null, TimeProvider? timeProvider = null)
{
    private readonly ConcurrentDictionary<string, InMemoryEventHubNamespace> _namespaces = new(StringComparer.OrdinalIgnoreCase);

    private readonly HooksExecutor<EventHubHookFilter, EventHubHookContext> _hooksExecutor = new();

    public string HostnameSuffix { get; } = hostnameSuffix ?? "eventhub.in-memory.example.com";

    internal TimeProvider TimeProvider { get; } = timeProvider ?? TimeProvider.System;


    public InMemoryEventHubNamespace AddNamespace(string? namespaceName = null)
    {
        if (namespaceName is not null && namespaceName.Contains('.'))
        {
            throw new ArgumentException($"Namespace name cannot contain dots. Got '{namespaceName}'");
        }


        namespaceName ??= GenerateNamespaceName();

        namespaceName = namespaceName.ToLowerInvariant();

        var ns = new InMemoryEventHubNamespace(namespaceName, this);

        if (!_namespaces.TryAdd(ns.FullyQualifiedNamespace, ns))
        {
            throw new InvalidOperationException($"Event Hub namespace '{namespaceName}' already exists.");
        }

        return ns;
    }

    public bool TryGetNamespace(string name, [NotNullWhen(true)] out InMemoryEventHubNamespace? result)
    {
        name = name.ToLowerInvariant();

        foreach (var (_, ns) in _namespaces)
        {
            if (ns.Name == name)
            {
                result = ns;
                return true;
            }
        }

        result = null;
        return false;
    }

    public InMemoryEventHubNamespace GetNamespace(string name)
    {
        if (!TryGetNamespace(name, out var result))
        {
            throw new InvalidOperationException($"Event Hub namespace '{name}' not found.");
        }

        return result;
    }

    public bool TryGetFullyQualifiedNamespace(string fullyQualifiedNamespace, [NotNullWhen(true)] out InMemoryEventHubNamespace? result)
    {
        fullyQualifiedNamespace = fullyQualifiedNamespace.ToLowerInvariant();

        return _namespaces.TryGetValue(fullyQualifiedNamespace, out result);
    }


    public InMemoryEventHubNamespace GetFullyQualifiedNamespace(string fullyQualifiedNamespace)
    {
        if (TryGetFullyQualifiedNamespace(fullyQualifiedNamespace, out var result))
        {
            return result;
        }

        throw new InvalidOperationException($"Event Hub namespace with hostname '{fullyQualifiedNamespace}' not found.");
    }

    /// <summary>
    /// Creates a producer for an event hub in the named namespace.
    /// </summary>
    public InMemoryEventHubProducerClient CreateProducerClient(string namespaceName, string eventHubName)
        => GetNamespace(namespaceName).CreateProducerClient(eventHubName);

    /// <summary>
    /// Creates a receiver that reads from the specified position in an event hub partition.
    /// </summary>
    public InMemoryPartitionReceiver CreatePartitionReceiver(
        string partitionId,
        EventPosition startingPosition,
        string namespaceName,
        string eventHubName)
        => CreatePartitionReceiver(InMemoryEventHub.DefaultConsumerGroupName, partitionId, startingPosition, namespaceName, eventHubName);

    /// <summary>
    /// Creates a receiver that reads from the specified position in an event hub partition for the given consumer group.
    /// </summary>
    public InMemoryPartitionReceiver CreatePartitionReceiver(
        string consumerGroup,
        string partitionId,
        EventPosition startingPosition,
        string namespaceName,
        string eventHubName)
        => GetNamespace(namespaceName).CreatePartitionReceiver(consumerGroup, partitionId, startingPosition, eventHubName);

    /// <summary>
    /// Creates a consumer for an event hub in the named namespace.
    /// </summary>
    public InMemoryEventHubConsumerClient CreateConsumerClient(string namespaceName, string eventHubName)
        => GetNamespace(namespaceName).CreateConsumerClient(eventHubName);

    /// <summary>
    /// Creates a consumer for the given consumer group of an event hub in the named namespace.
    /// </summary>
    public InMemoryEventHubConsumerClient CreateConsumerClient(string consumerGroup, string namespaceName, string eventHubName)
        => GetNamespace(namespaceName).CreateConsumerClient(consumerGroup, eventHubName);

    public IHookRegistration AddHook<TContext>(Func<EventHubHookBuilder, EventHubHook<TContext>> buildHook) where TContext : EventHubHookContext
    {
        var hook = buildHook(new());

        return _hooksExecutor.AddHook(hook.HookFunction, hook.Filter);
    }

    internal Task ExecuteHooksAsync<TContext>(TContext context) where TContext : EventHubHookContext
    {
        return _hooksExecutor.ExecuteHooksAsync(context);
    }

    internal string GetNamespaceNameFromHostname(string hostname)
    {
        hostname = hostname.ToLowerInvariant();

        if (!hostname.EndsWith(HostnameSuffix))
        {
            throw new FormatException($"Event Hub namespace host name is expected to end with '{HostnameSuffix}'. Got {hostname}.");
        }


        return hostname[..(hostname.Length - HostnameSuffix.Length - 1)];
    }

    private static string GenerateNamespaceName() => Guid.NewGuid().ToString();
}





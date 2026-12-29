using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Spotflow.InMemory.Azure.Hooks;
using Spotflow.InMemory.Azure.Hooks.Internals;
using Spotflow.InMemory.Azure.Storage.Blobs;
using Spotflow.InMemory.Azure.Storage.Hooks;
using Spotflow.InMemory.Azure.Storage.Hooks.Contexts;
using Spotflow.InMemory.Azure.Storage.Hooks.Internals;
using Spotflow.InMemory.Azure.Storage.Resources;
using Spotflow.InMemory.Azure.Storage.Tables;

namespace Spotflow.InMemory.Azure.Storage;

public class InMemoryStorageProvider(string? hostnameSuffix = null, TimeProvider? timeProvider = null, ILoggerFactory? loggerFactory = null, bool disableTestTimeChecks = false)
{
    private readonly ConcurrentDictionary<string, InMemoryStorageAccount> _storageAccounts = new();

    private readonly HooksExecutor<StorageHookFilter, StorageHookContext> _hooksExecutor = new();

    internal bool DisableTestTimeChecks { get; } = disableTestTimeChecks;

    internal TimeProvider TimeProvider { get; } = timeProvider ?? TimeProvider.System;
    internal ILoggerFactory LoggerFactory { get; } = loggerFactory ?? NullLoggerFactory.Instance;
    public string HostnameSuffix { get; } = hostnameSuffix ?? "storage.in-memory.example.com";

    public InMemoryStorageAccount AddAccount(string? accountName = null)
    {
        accountName ??= GenerateAccountName();

        accountName = accountName.ToLowerInvariant();

        var storageAccount = new InMemoryStorageAccount(accountName, this);

        if (!_storageAccounts.TryAdd(accountName, storageAccount))
        {
            throw new InvalidOperationException($"Storage account '{accountName}' already exists.");
        }

        return storageAccount;
    }

    public bool TryGetAccount(string accountName, [NotNullWhen(true)] out InMemoryStorageAccount? result)
    {
        accountName = accountName.ToLowerInvariant();

        return _storageAccounts.TryGetValue(accountName, out result);
    }

    public InMemoryStorageAccount GetAccount(string accountName)
    {
        if (!TryGetAccount(accountName, out var account))
        {
            throw new InvalidOperationException($"Storage account '{accountName}' not found.");
        }

        return account;
    }

    /// <summary>
    /// Creates a blob service client for the named account, or the only account if no name is specified.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The named account does not exist, or the name was omitted and the provider does not have exactly one account.
    /// </exception>
    public InMemoryBlobServiceClient CreateBlobServiceClient(string? accountName = null, bool useConnectionString = false)
        => ResolveAccount(accountName).CreateBlobServiceClient(useConnectionString);

    /// <summary>
    /// Creates a client for a blob container in the named account.
    /// </summary>
    public InMemoryBlobContainerClient CreateBlobContainerClient(string accountName, string blobContainerName, bool useConnectionString = false)
        => GetAccount(accountName).CreateBlobContainerClient(blobContainerName, useConnectionString);

    /// <summary>
    /// Creates a table service client for the named account, or the only account if no name is specified.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The named account does not exist, or the name was omitted and the provider does not have exactly one account.
    /// </exception>
    public InMemoryTableServiceClient CreateTableServiceClient(string? accountName = null)
        => ResolveAccount(accountName).CreateTableServiceClient();

    /// <summary>
    /// Creates a client for a table in the named account.
    /// </summary>
    public InMemoryTableClient CreateTableClient(string accountName, string tableName)
        => GetAccount(accountName).CreateTableClient(tableName);

    public IHookRegistration AddHook<TContext>(Func<StorageHookBuilder, StorageHook<TContext>> hook) where TContext : StorageHookContext
    {
        var completedHook = hook(new());

        return _hooksExecutor.AddHook(completedHook.HookFunction, completedHook.Filter);
    }

    internal Task ExecuteHooksAsync<TContext>(TContext context) where TContext : StorageHookContext
    {
        return _hooksExecutor.ExecuteHooksAsync(context);
    }

    private InMemoryStorageAccount ResolveAccount(string? accountName)
        => accountName is null ? _storageAccounts.Values.Single() : GetAccount(accountName);

    private static string GenerateAccountName() => Guid.NewGuid().ToString().Replace("-", string.Empty)[..24];
}



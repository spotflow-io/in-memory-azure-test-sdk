using System.Diagnostics.CodeAnalysis;

using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;

using Spotflow.InMemory.Azure.Internals;
using Spotflow.InMemory.Azure.Storage.Blobs.Hooks;
using Spotflow.InMemory.Azure.Storage.Blobs.Hooks.Contexts;
using Spotflow.InMemory.Azure.Storage.Blobs.Internals;
using Spotflow.InMemory.Azure.Storage.Internals;
using Spotflow.InMemory.Azure.Storage.Resources;

namespace Spotflow.InMemory.Azure.Storage.Blobs;

public class InMemoryBlobContainerClient : BlobContainerClient
{
    private const int _defaultMaxPageSize = 5000;

    private readonly BlobContainerScope _scope;

    private readonly string? _connectionString;
    private readonly StorageSharedKeyCredential? _sharedKey;

    #region Constructors

    public InMemoryBlobContainerClient(string connectionString, string blobContainerName, InMemoryStorageProvider provider)
        : this(connectionString, null, blobContainerName, provider) { }

    public InMemoryBlobContainerClient(Uri blobContainerUri, InMemoryStorageProvider provider)
        : this(null, blobContainerUri, null, provider) { }

    public static InMemoryBlobContainerClient FromAccount(InMemoryStorageAccount account, string blobContainerName, bool useConnectionString = false)
    {
        if (useConnectionString)
        {
            return new(connectionString: account.GetConnectionString(), blobContainerName, account.Provider);
        }
        else
        {
            var blobContainerUri = BlobUriUtils.UriForContainer(account.BlobServiceUri, blobContainerName);
            return new(blobContainerUri, account.Provider);
        }
    }

    private InMemoryBlobContainerClient(string? connectionString, Uri? uri, string? blobContainerName, InMemoryStorageProvider provider)
    {
        var builder = BlobUriUtils.BuilderForContainer(connectionString, uri, blobContainerName, provider);

        Uri = builder.ToUri();
        AccountName = builder.AccountName;
        Name = builder.BlobContainerName;
        Provider = provider;
        _scope = new(builder.AccountName, builder.BlobContainerName);
        _connectionString = connectionString;

        if (connectionString is not null && StorageConnectionStringUtils.TryGetSharedKey(connectionString, out var sharedKey))
        {
            _sharedKey = sharedKey;
        }

    }

    #endregion


    #region Properties

    public override Uri Uri { get; }
    public override string AccountName { get; }
    public override string Name { get; }

    [MemberNotNullWhen(true, nameof(_sharedKey))]
    public override bool CanGenerateSasUri => _sharedKey is not null;

    #endregion

    public InMemoryStorageProvider Provider { get; }

    #region Get Client

    protected override InMemoryBlobServiceClient GetParentBlobServiceClientCore()
    {
        var serviceUri = Provider.GetAccount(AccountName).BlobServiceUri;
        return new InMemoryBlobServiceClient(serviceUri, Provider);
    }

    public override InMemoryBlobClient GetBlobClient(string blobName)
    {
        if (_connectionString is not null)
        {
            return new InMemoryBlobClient(_connectionString, _scope.ContainerName, blobName, Provider);
        }

        var blobUri = BlobUriUtils.UriForBlob(Uri, Name, blobName);
        return new InMemoryBlobClient(blobUri, Provider);
    }

    protected override InMemoryBlobClient GetBlobBaseClientCore(string blobName) => GetBlobClient(blobName);

    /// <remarks>
    /// Hides the <c>SpecializedBlobExtensions.GetBlobBatchClient(BlobContainerClient)</c> extension method
    /// which cannot be overriden. The extension method is used instead when this client is accessed
    /// via the <see cref="BlobContainerClient"/> static type.
    /// </remarks>
    public InMemoryBlobBatchClient GetBlobBatchClient() => new(this);

    protected override InMemoryBlockBlobClient GetBlockBlobClientCore(string blobName)
    {
        if (_connectionString is not null)
        {
            return new InMemoryBlockBlobClient(_connectionString, _scope.ContainerName, blobName, Provider);
        }

        var blobUri = BlobUriUtils.UriForBlob(Uri, Name, blobName);
        return new InMemoryBlockBlobClient(blobUri, Provider);
    }

    #endregion

    #region Create If Not Exists

    public override Response<BlobContainerInfo> CreateIfNotExists(PublicAccessType publicAccessType = PublicAccessType.None, IDictionary<string, string>? metadata = null, BlobContainerEncryptionScopeOptions? encryptionScopeOptions = null, CancellationToken cancellationToken = default)
    {
        return CreateIfNotExistsAsync(publicAccessType, metadata, encryptionScopeOptions, cancellationToken).EnsureCompleted();
    }

    public override async Task<Response<BlobContainerInfo>> CreateIfNotExistsAsync(PublicAccessType publicAccessType = PublicAccessType.None, IDictionary<string, string>? metadata = null, BlobContainerEncryptionScopeOptions? encryptionScopeOptions = null, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        (var info, var added) = await CreateIfNotExistsCoreAsync(metadata, cancellationToken);

        return added switch
        {
            true => InMemoryResponse.FromValue(info, 201),
            false => InMemoryResponse.FromValue(info, 409)
        };
    }

    public override Task<Response<BlobContainerInfo>> CreateIfNotExistsAsync(PublicAccessType publicAccessType, IDictionary<string, string> metadata, CancellationToken cancellationToken)
    {
        return CreateIfNotExistsAsync(publicAccessType, metadata, null, cancellationToken);
    }

    public override Response<BlobContainerInfo> CreateIfNotExists(PublicAccessType publicAccessType, IDictionary<string, string> metadata, CancellationToken cancellationToken)
    {
        return CreateIfNotExists(publicAccessType, metadata, null, cancellationToken);
    }

    private async Task<(BlobContainerInfo, bool)> CreateIfNotExistsCoreAsync(IDictionary<string, string>? metadata, CancellationToken cancellationToken)
    {
        var beforeContext = new ContainerCreateBeforeHookContext(_scope, Provider, cancellationToken)
        {
            CreateIfNotExists = true
        };

        await ExecuteBeforeHooksAsync(beforeContext);

        var blobService = GetBlobService();

        if (!blobService.TryAddBlobContainer(Name, metadata, out var container, out var error))
        {
            if (error is InMemoryBlobService.CreateContainerError.ContainerAlreadyExists containerAlreadyExists)
            {
                return (GetInfo(containerAlreadyExists.ExistingContainer), false);
            }

            throw error.GetClientException();
        }

        var containerInfo = GetInfo(container);

        var afterContext = new ContainerCreateAfterHookContext(beforeContext)
        {
            ContainerInfo = containerInfo
        };

        await ExecuteAfterHooksAsync(afterContext);

        return (containerInfo, true);

    }

    #endregion

    #region Create

    public override Response<BlobContainerInfo> Create(PublicAccessType publicAccessType = PublicAccessType.None, IDictionary<string, string>? metadata = null, BlobContainerEncryptionScopeOptions? encryptionScopeOptions = null, CancellationToken cancellationToken = default)
    {
        var info = CreateCoreAsync(metadata, cancellationToken).EnsureCompleted();
        return InMemoryResponse.FromValue(info, 201);
    }

    public override Response<BlobContainerInfo> Create(PublicAccessType publicAccessType, IDictionary<string, string> metadata, CancellationToken cancellationToken)
    {
        return Create(publicAccessType, metadata, null, cancellationToken);
    }

    public override async Task<Response<BlobContainerInfo>> CreateAsync(PublicAccessType publicAccessType = PublicAccessType.None, IDictionary<string, string>? metadata = null, BlobContainerEncryptionScopeOptions? encryptionScopeOptions = null, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        var info = await CreateCoreAsync(metadata, cancellationToken);
        return InMemoryResponse.FromValue(info, 201);
    }

    public override Task<Response<BlobContainerInfo>> CreateAsync(PublicAccessType publicAccessType, IDictionary<string, string> metadata, CancellationToken cancellationToken)
    {
        return CreateAsync(publicAccessType, metadata, null, cancellationToken);
    }

    private async Task<BlobContainerInfo> CreateCoreAsync(IDictionary<string, string>? metadata, CancellationToken cancellationToken)
    {
        var beforeContext = new ContainerCreateBeforeHookContext(_scope, Provider, cancellationToken)
        {
            CreateIfNotExists = false
        };

        await ExecuteBeforeHooksAsync(beforeContext);

        var blobService = GetBlobService();

        if (!blobService.TryAddBlobContainer(Name, metadata, out var container, out var error))
        {
            throw error.GetClientException();
        }

        var result = GetInfo(container);

        var afterContext = new ContainerCreateAfterHookContext(beforeContext)
        {
            ContainerInfo = result
        };

        await ExecuteAfterHooksAsync(afterContext);

        return result;
    }

    #endregion

    #region Get Blobs

    public override AsyncPageable<BlobItem> GetBlobsAsync(
        BlobTraits traits = BlobTraits.None,
        BlobStates states = BlobStates.None,
        string? prefix = null,
        CancellationToken cancellationToken = default)
    {
        var options = new GetBlobsOptions
        {
            Prefix = prefix,
            Traits = traits,
            States = states
        };

        return GetBlobsAsync(options, cancellationToken);
    }

    public override AsyncPageable<BlobItem> GetBlobsAsync(GetBlobsOptions? options = null, CancellationToken cancellationToken = default)
    {
        var blobs = GetBlobsCore(options);
        return new InMemoryPageable.YieldingAsync<BlobItem>(blobs, _defaultMaxPageSize, BlobPaging.Instance);
    }

    public override Pageable<BlobItem> GetBlobs(
        BlobTraits traits = BlobTraits.None,
        BlobStates states = BlobStates.None,
        string? prefix = null,
        CancellationToken cancellationToken = default)
    {
        var options = new GetBlobsOptions
        {
            Prefix = prefix,
            Traits = traits,
            States = states
        };

        return GetBlobs(options, cancellationToken);
    }

    public override Pageable<BlobItem> GetBlobs(GetBlobsOptions? options = null, CancellationToken cancellationToken = default)
    {
        var blobs = GetBlobsCore(options);
        return new InMemoryPageable.Sync<BlobItem>(blobs, _defaultMaxPageSize, BlobPaging.Instance);
    }

    private IReadOnlyList<BlobItem> GetBlobsCore(GetBlobsOptions? options)
    {
        var container = GetContainer();

        var prefix = options?.Prefix;
        var traits = options?.Traits ?? BlobTraits.None;
        var states = options?.States ?? BlobStates.None;

        if (traits != BlobTraits.Metadata && traits != BlobTraits.None)
        {
            throw BlobExceptionFactory.FeatureNotSupported($"Traits flags other than {nameof(BlobTraits.Metadata)}");
        }

        if (states != BlobStates.Uncommitted && states != BlobStates.None)
        {
            throw BlobExceptionFactory.FeatureNotSupported($"States flags other than {nameof(BlobStates.Uncommitted)}");
        }

        if (options?.StartFrom is not null)
        {
            throw BlobExceptionFactory.FeatureNotSupported($"{nameof(GetBlobsOptions.StartFrom)}");
        }

        return container.GetBlobs(
            prefix,
            includeMetadata: traits.HasFlag(BlobTraits.Metadata),
            includeUncommittedBlobs: states.HasFlag(BlobStates.Uncommitted));
    }

    #endregion

    #region Get Blobs By Hierarchy

    public override AsyncPageable<BlobHierarchyItem> GetBlobsByHierarchyAsync(
        BlobTraits traits = BlobTraits.None,
        BlobStates states = BlobStates.None,
        string? delimiter = null,
        string? prefix = null,
        CancellationToken cancellationToken = default)
    {
        var options = new GetBlobsByHierarchyOptions
        {
            Prefix = prefix,
            Delimiter = delimiter,
            Traits = traits,
            States = states
        };

        return GetBlobsByHierarchyAsync(options, cancellationToken);
    }

    public override AsyncPageable<BlobHierarchyItem> GetBlobsByHierarchyAsync(GetBlobsByHierarchyOptions? options = null, CancellationToken cancellationToken = default)
    {
        var items = GetBlobsByHierarchyCoreAsync(options).EnsureCompleted();
        return new InMemoryPageable.YieldingAsync<BlobHierarchyItem>(items, _defaultMaxPageSize, BlobHierarchyPaging.Instance);
    }

    public override Pageable<BlobHierarchyItem> GetBlobsByHierarchy(
        BlobTraits traits = BlobTraits.None,
        BlobStates states = BlobStates.None,
        string? delimiter = null,
        string? prefix = null,
        CancellationToken cancellationToken = default)
    {

        var options = new GetBlobsByHierarchyOptions
        {
            Prefix = prefix,
            Delimiter = delimiter,
            Traits = traits,
            States = states
        };

        return GetBlobsByHierarchy(options, cancellationToken);
    }

    public override Pageable<BlobHierarchyItem> GetBlobsByHierarchy(GetBlobsByHierarchyOptions? options = null, CancellationToken cancellationToken = default)
    {
        var items = GetBlobsByHierarchyCoreAsync(options).EnsureCompleted();
        return new InMemoryPageable.Sync<BlobHierarchyItem>(items, _defaultMaxPageSize, BlobHierarchyPaging.Instance);
    }


    private async Task<IReadOnlyList<BlobHierarchyItem>> GetBlobsByHierarchyCoreAsync(GetBlobsByHierarchyOptions? options)
    {
        await Task.Yield();

        var prefix = options?.Prefix;

        var simpleOptions = new GetBlobsOptions
        {
            Prefix = prefix,
            Traits = options?.Traits ?? BlobTraits.None,
            States = options?.States ?? BlobStates.None,
            StartFrom = options?.StartFrom
        };

        var blobs = GetBlobsCore(simpleOptions);

        var delimiter = options?.Delimiter;


        if (delimiter is null)
        {
            return blobs.Select(i => BlobsModelFactory.BlobHierarchyItem(null, i)).ToArray();
        }

        var items = new List<BlobHierarchyItem>();

        string? previousDirectory = null;

        foreach (var blob in blobs)
        {
            var name = blob.Name[(prefix?.Length ?? 0)..];

            var delimiterIndex = name.IndexOf(delimiter, StringComparison.Ordinal);

            if (delimiterIndex is -1)
            {
                items.Add(BlobsModelFactory.BlobHierarchyItem(null, blob));
            }
            else
            {
                var currentDirectory = name[..delimiterIndex];

                if (previousDirectory != currentDirectory)
                {
                    items.Add(BlobsModelFactory.BlobHierarchyItem($"{prefix}{currentDirectory}{delimiter}", null));
                    previousDirectory = currentDirectory;
                }

            }
        }

        return items;
    }

    #endregion

    #region Exists

    public override Response<bool> Exists(CancellationToken cancellationToken = default)
    {
        var service = GetBlobService();

        return service.ContainerExists(Name) switch
        {
            true => InMemoryResponse.FromValue(true, 200),
            false => InMemoryResponse.FromValue(false, 404)
        };
    }

    public override Task<Response<bool>> ExistsAsync(CancellationToken cancellationToken = default)
    {
        var result = Exists(cancellationToken);
        return Task.FromResult(result);
    }

    #endregion

    #region Get Properties

    public override Response<BlobContainerProperties> GetProperties(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        var container = GetContainer();

        if (!container.TryGetProperties(conditions?.LeaseId, out var properties, out var error))
        {
            throw error.GetClientException();
        }

        CheckConditions(properties.ETag, conditions);

        return InMemoryResponse.FromValue(properties, 200);
    }

    public override async Task<Response<BlobContainerProperties>> GetPropertiesAsync(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        return GetProperties(conditions, cancellationToken);
    }

    #endregion

    #region Upload Blob
    public override Response<BlobContentInfo> UploadBlob(string blobName, Stream content, CancellationToken cancellationToken = default)
    {
        var blobClient = GetBlobClient(blobName);
        return blobClient.Upload(content, cancellationToken);
    }

    public override async Task<Response<BlobContentInfo>> UploadBlobAsync(string blobName, Stream content, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        var blobClient = GetBlobClient(blobName);
        return await blobClient.UploadAsync(content, cancellationToken);
    }

    public override Response<BlobContentInfo> UploadBlob(string blobName, BinaryData content, CancellationToken cancellationToken = default)
    {
        var blobClient = GetBlobClient(blobName);
        return blobClient.Upload(content, cancellationToken);
    }

    public override async Task<Response<BlobContentInfo>> UploadBlobAsync(string blobName, BinaryData content, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        var blobClient = GetBlobClient(blobName);
        return await blobClient.UploadAsync(content, cancellationToken);
    }

    #endregion

    #region Delete Blob

    public override Response DeleteBlob(string blobName, DeleteSnapshotsOption snapshotsOption = DeleteSnapshotsOption.None, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        var blobClient = GetBlobBaseClientCore(blobName);
        return blobClient.Delete(snapshotsOption, conditions, cancellationToken);
    }

    public override async Task<Response> DeleteBlobAsync(string blobName, DeleteSnapshotsOption snapshotsOption = DeleteSnapshotsOption.None, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        return DeleteBlob(blobName, snapshotsOption, conditions, cancellationToken);
    }

    public override Response<bool> DeleteBlobIfExists(string blobName, DeleteSnapshotsOption snapshotsOption = DeleteSnapshotsOption.None, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        var blobClient = GetBlobBaseClientCore(blobName);
        return blobClient.DeleteIfExists(snapshotsOption, conditions, cancellationToken);
    }

    public override async Task<Response<bool>> DeleteBlobIfExistsAsync(string blobName, DeleteSnapshotsOption snapshotsOption = DeleteSnapshotsOption.None, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        return DeleteBlobIfExists(blobName, snapshotsOption, conditions, cancellationToken);
    }

    #endregion

    #region Delete

    public override Response Delete(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        DeleteCoreAsync(deleteIfExists: false, conditions, cancellationToken).EnsureCompleted();
        return new InMemoryResponse(202);
    }

    public override async Task<Response> DeleteAsync(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        await DeleteCoreAsync(deleteIfExists: false, conditions, cancellationToken);
        return new InMemoryResponse(202);
    }

    public override Response<bool> DeleteIfExists(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        var deleted = DeleteCoreAsync(deleteIfExists: true, conditions, cancellationToken).EnsureCompleted();
        return InMemoryResponse.FromValue(deleted, deleted ? 202 : 404);
    }

    public override async Task<Response<bool>> DeleteIfExistsAsync(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        var deleted = await DeleteCoreAsync(deleteIfExists: true, conditions, cancellationToken);
        return InMemoryResponse.FromValue(deleted, deleted ? 202 : 404);
    }

    private async Task<bool> DeleteCoreAsync(bool deleteIfExists, BlobRequestConditions? conditions, CancellationToken cancellationToken)
    {
        var beforeContext = new ContainerDeleteBeforeHookContext(_scope, Provider, cancellationToken)
        {
            DeleteIfExists = deleteIfExists,
            Conditions = conditions
        };

        await ExecuteBeforeHooksAsync(beforeContext);
        cancellationToken.ThrowIfCancellationRequested();

        var blobService = GetBlobService();
        if (!blobService.TryDeleteBlobContainerIfExists(Name, conditions, out var deleted, out var error))
        {
            throw error.GetClientException();
        }

        if (!deleted.Value)
        {
            if (deleteIfExists)
            {
                return false;
            }

            throw BlobExceptionFactory.ContainerNotFound(Name, blobService);
        }

        await ExecuteAfterHooksAsync(new ContainerDeleteAfterHookContext(beforeContext));
        return true;
    }

    #endregion

    #region SAS

    public override Uri GenerateSasUri(BlobContainerSasPermissions permissions, DateTimeOffset expiresOn) => GenerateSasUri(permissions, expiresOn, out _);

    public override Uri GenerateSasUri(BlobSasBuilder builder) => GenerateSasUri(builder, out _);

    public override Uri GenerateSasUri(BlobContainerSasPermissions permissions, DateTimeOffset expiresOn, out string stringToSign)
    {
        var blobSasBuilder = new BlobSasBuilder(permissions, expiresOn);
        return GenerateSasUri(blobSasBuilder, out stringToSign);
    }

    public override Uri GenerateSasUri(BlobSasBuilder builder, out string stringToSign)
    {
        if (!CanGenerateSasUri)
        {
            throw BlobExceptionFactory.SharedKeyCredentialNotSet();
        }

        return BlobUriUtils.GenerateContainerSasUri(Uri, Name, builder, _sharedKey, out stringToSign);
    }

    #endregion

    private InMemoryBlobService GetBlobService()
    {
        if (!Provider.TryGetAccount(AccountName, out var account))
        {
            throw BlobExceptionFactory.BlobServiceNotFound(AccountName, Provider);
        }

        return account.BlobService;
    }

    private void CheckConditions(ETag? currentETag, BlobRequestConditions? conditions)
    {
        if (!ConditionChecker.CheckConditions(currentETag, conditions?.IfMatch, conditions?.IfNoneMatch, out var error))
        {
            throw BlobExceptionFactory.ConditionNotMet(error.ConditionType, AccountName, Name, error.Message);
        }
    }

    internal InMemoryBlobContainer GetContainerCore()
    {
        var blobService = GetBlobService();

        if (!blobService.TryGetBlobContainer(Name, out var container))
        {
            throw BlobExceptionFactory.ContainerNotFound(Name, blobService);
        }

        return container;
    }

    private InMemoryBlobContainer GetContainer() => GetContainerCore();

    private static BlobContainerInfo GetInfo(InMemoryBlobContainer container)
    {
        var properties = container.GetProperties();
        return BlobsModelFactory.BlobContainerInfo(properties.ETag, properties.LastModified);
    }
    private Task ExecuteBeforeHooksAsync<TContext>(TContext context) where TContext : ContainerBeforeHookContext
    {
        return Provider.ExecuteHooksAsync(context);
    }

    private Task ExecuteAfterHooksAsync<TContext>(TContext context) where TContext : ContainerAfterHookContext
    {
        return Provider.ExecuteHooksAsync(context);
    }

    #region Unsupported

    protected override AppendBlobClient GetAppendBlobClientCore(string blobName)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    protected override PageBlobClient GetPageBlobClientCore(string blobName)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    protected override InMemoryBlobLeaseClient GetBlobLeaseClientCore(string leaseId)
    {
        return new(this, leaseId);
    }

    public override Response<BlobContainerInfo> SetMetadata(IDictionary<string, string> metadata, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Task<Response<BlobContainerInfo>> SetMetadataAsync(IDictionary<string, string> metadata, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Response<BlobContainerAccessPolicy> GetAccessPolicy(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Task<Response<BlobContainerAccessPolicy>> GetAccessPolicyAsync(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Response<BlobContainerInfo> SetAccessPolicy(PublicAccessType accessType = PublicAccessType.None, IEnumerable<BlobSignedIdentifier>? permissions = null, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Task<Response<BlobContainerInfo>> SetAccessPolicyAsync(PublicAccessType accessType = PublicAccessType.None, IEnumerable<BlobSignedIdentifier>? permissions = null, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Pageable<TaggedBlobItem> FindBlobsByTags(string tagFilterSqlExpression, CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override AsyncPageable<TaggedBlobItem> FindBlobsByTagsAsync(string tagFilterSqlExpression, CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Response<AccountInfo> GetAccountInfo(CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Task<Response<AccountInfo>> GetAccountInfoAsync(CancellationToken cancellationToken = default)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Uri GenerateUserDelegationSasUri(BlobContainerSasPermissions permissions, DateTimeOffset expiresOn, UserDelegationKey userDelegationKey)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Uri GenerateUserDelegationSasUri(BlobContainerSasPermissions permissions, DateTimeOffset expiresOn, UserDelegationKey userDelegationKey, out string stringToSign)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Uri GenerateUserDelegationSasUri(BlobSasBuilder builder, UserDelegationKey userDelegationKey)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    public override Uri GenerateUserDelegationSasUri(BlobSasBuilder builder, UserDelegationKey userDelegationKey, out string stringToSign)
    {
        throw BlobExceptionFactory.MethodNotSupported();
    }

    #endregion

    private sealed class BlobPaging : InMemoryPaging<BlobItem>
    {
        public static BlobPaging Instance { get; } = new();

        public override InMemoryPageKey GetKey(BlobItem blob, int position) => new(blob.Name);
    }

    private sealed class BlobHierarchyPaging : InMemoryPaging<BlobHierarchyItem>
    {
        public static BlobHierarchyPaging Instance { get; } = new();

        public override InMemoryPageKey GetKey(BlobHierarchyItem item, int position) => new(item.Prefix ?? item.Blob.Name);

        // Directories are listed first within each page.
        public override IEnumerable<BlobHierarchyItem> ArrangePage(IEnumerable<BlobHierarchyItem> items) => items.OrderByDescending(i => i.IsPrefix);
    }
}

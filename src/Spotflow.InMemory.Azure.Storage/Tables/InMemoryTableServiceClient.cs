using System.Linq.Expressions;

using Azure;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;
using Azure.Data.Tables.Sas;

using Spotflow.InMemory.Azure.Internals;
using Spotflow.InMemory.Azure.Storage.Resources;
using Spotflow.InMemory.Azure.Storage.Tables.Internals;

namespace Spotflow.InMemory.Azure.Storage.Tables;

public class InMemoryTableServiceClient : TableServiceClient
{
    private const int _defaultMaxPerPage = 1000;

    #region Constructors

    public InMemoryTableServiceClient(string connectionString, InMemoryStorageProvider provider) : this(connectionString, null, provider) { }

    public InMemoryTableServiceClient(Uri tableServiceUri, InMemoryStorageProvider provider) : this(null, tableServiceUri, provider) { }

    private InMemoryTableServiceClient(string? connectionString, Uri? uri, InMemoryStorageProvider provider)
    {
        var builder = TableUriUtils.BuilderForService(connectionString, uri, provider);

        Uri = builder.ToUri();
        Provider = provider;
        AccountName = builder.AccountName;
    }

    public static InMemoryTableServiceClient FromAccount(InMemoryStorageAccount account)
    {
        return new(account.TableServiceUri, account.Provider);
    }

    #endregion

    public override Uri Uri { get; }
    public override string AccountName { get; }
    public InMemoryStorageProvider Provider { get; }

    public override InMemoryTableClient GetTableClient(string tableName)
    {
        var uriBuilder = new TableUriBuilder(Uri)
        {
            Tablename = tableName
        };

        return new InMemoryTableClient(uriBuilder.ToUri(), Provider);
    }

    #region Create Table

    public override Response<TableItem> CreateTable(string tableName, CancellationToken cancellationToken = default)
    {
        var client = GetTableClient(tableName);
        return client.Create(cancellationToken);
    }

    public override async Task<Response<TableItem>> CreateTableAsync(string tableName, CancellationToken cancellationToken = default)
    {
        var client = GetTableClient(tableName);
        return await client.CreateAsync(cancellationToken);
    }

    public override Response<TableItem> CreateTableIfNotExists(string tableName, CancellationToken cancellationToken = default)
    {
        var client = GetTableClient(tableName);
        return client.CreateIfNotExists(cancellationToken);
    }

    public override async Task<Response<TableItem>> CreateTableIfNotExistsAsync(string tableName, CancellationToken cancellationToken = default)
    {
        var client = GetTableClient(tableName);
        return await client.CreateIfNotExistsAsync(cancellationToken);
    }

    #endregion

    #region Delete Table
    public override Response DeleteTable(string tableName, CancellationToken cancellationToken = default)
    {
        var client = GetTableClient(tableName);
        return client.Delete(cancellationToken);
    }

    public override async Task<Response> DeleteTableAsync(string tableName, CancellationToken cancellationToken = default)
    {
        var client = GetTableClient(tableName);
        return await client.DeleteAsync(cancellationToken);
    }
    #endregion

    #region Query

    public override AsyncPageable<TableItem> QueryAsync(string? filter = null, int? maxPerPage = null, CancellationToken cancellationToken = default)
    {
        var matcher = new TextQueryFilterMatcher(filter, Provider.LoggerFactory);
        var tables = QueryCoreAsync(matcher.IsMatchTableName, cancellationToken).EnsureCompleted();
        return new InMemoryPageable.YieldingAsync<TableItem>(tables, maxPerPage ?? _defaultMaxPerPage, TablePaging.Instance);
    }

    public override Pageable<TableItem> Query(string? filter = null, int? maxPerPage = null, CancellationToken cancellationToken = default)
    {
        var matcher = new TextQueryFilterMatcher(filter, Provider.LoggerFactory);
        var tables = QueryCoreAsync(matcher.IsMatchTableName, cancellationToken).EnsureCompleted();
        return new InMemoryPageable.Sync<TableItem>(tables, maxPerPage ?? _defaultMaxPerPage, TablePaging.Instance);
    }

    public override AsyncPageable<TableItem> QueryAsync(FormattableString filter, int? maxPerPage = null, CancellationToken cancellationToken = default)
    {
        return QueryAsync(CreateQueryFilter(filter), maxPerPage, cancellationToken);
    }

    public override Pageable<TableItem> Query(FormattableString filter, int? maxPerPage = null, CancellationToken cancellationToken = default)
    {
        return Query(CreateQueryFilter(filter), maxPerPage, cancellationToken);
    }

    public override AsyncPageable<TableItem> QueryAsync(Expression<Func<TableItem, bool>> filter, int? maxPerPage = null, CancellationToken cancellationToken = default)
    {
        return QueryAsync(CreateQueryFilter(filter), maxPerPage, cancellationToken);
    }

    public override Pageable<TableItem> Query(Expression<Func<TableItem, bool>> filter, int? maxPerPage = null, CancellationToken cancellationToken = default)
    {
        return Query(CreateQueryFilter(filter), maxPerPage, cancellationToken);
    }

    private async Task<IReadOnlyList<TableItem>> QueryCoreAsync(
        Func<string, bool> filter, CancellationToken cancellationToken)
    {
        await Task.Yield();

        cancellationToken.ThrowIfCancellationRequested();

        return GetService().GetTableNames()
            .Where(matchesFilter)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ThenBy(name => name, StringComparer.Ordinal)
            .Select(name => TableModelFactory.TableItem(name))
            .ToList();

        bool matchesFilter(string name)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return filter(name);
        }
    }

    private InMemoryTableService GetService()
    {
        if (!Provider.TryGetAccount(AccountName, out var account))
        {
            throw TableExceptionFactory.TableServiceNotFound(AccountName, Provider);
        }

        return account.TableService;
    }

    #endregion

    #region Unsupported

    public override TableAccountSasBuilder GetSasBuilder(TableAccountSasPermissions permissions, TableAccountSasResourceTypes resourceTypes, DateTimeOffset expiresOn)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override TableAccountSasBuilder GetSasBuilder(string rawPermissions, TableAccountSasResourceTypes resourceTypes, DateTimeOffset expiresOn)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override Response SetProperties(TableServiceProperties properties, CancellationToken cancellationToken = default)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override Task<Response> SetPropertiesAsync(TableServiceProperties properties, CancellationToken cancellationToken = default)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override Response<TableServiceProperties> GetProperties(CancellationToken cancellationToken = default)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override Task<Response<TableServiceProperties>> GetPropertiesAsync(CancellationToken cancellationToken = default)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override Task<Response<TableServiceStatistics>> GetStatisticsAsync(CancellationToken cancellationToken = default)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override Response<TableServiceStatistics> GetStatistics(CancellationToken cancellationToken = default)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override Uri GenerateSasUri(TableAccountSasPermissions permissions, TableAccountSasResourceTypes resourceTypes, DateTimeOffset expiresOn)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    public override Uri GenerateSasUri(TableAccountSasBuilder builder)
    {
        throw TableExceptionFactory.MethodNotSupported();
    }

    #endregion

    private sealed class TablePaging : InMemoryPaging<TableItem>
    {
        public static TablePaging Instance { get; } = new();

        public override InMemoryPageKey GetKey(TableItem table, int position) => new(table.Name.ToUpperInvariant(), table.Name);

        // Azure compares tokens it did not issue as raw, case-insensitive table names.
        public override InMemoryPageKey ParseUnrecognizedToken(string token) => new(token.ToUpperInvariant());
    }
}

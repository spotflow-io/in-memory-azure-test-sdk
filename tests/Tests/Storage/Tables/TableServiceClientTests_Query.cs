using Azure;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;

using Spotflow.InMemory.Azure.Storage;
using Spotflow.InMemory.Azure.Storage.Tables;

using Tests.Utils;

namespace Tests.Storage.Tables;

[TestClass]
public class TableServiceClientTests_Query
{
    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Query_Tables_With_Linq_Should_Succeed()
    {
        var serviceClient = ImplementationProvider.GetTableServiceClient();

        using var tables = new TestTables(serviceClient, "A", "B", "C");

        var start = tables.Name("B");
        var end = tables.Name("D");

        var result = serviceClient.Query(t => t.Name.CompareTo(start) >= 0 && t.Name.CompareTo(end) < 0);

        result.Select(t => t.Name).Should().Equal(tables.Name("B"), tables.Name("C"));
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow("TableName eq '{prefix}A'", new[] { "A" }, DisplayName = "Point query with result.")]
    [DataRow("TableName eq '{prefix}D'", new string[] { }, DisplayName = "Point query without results.")]
    [DataRow("TableName eq '{prefix}A' or TableName eq '{prefix}C'", new[] { "A", "C" }, DisplayName = "OR query.")]
    [DataRow("TableName ge '{prefix}B' and TableName lt '{prefix}D'", new[] { "B", "C" }, DisplayName = "Range query.")]
    public void Query_Tables_With_String_Should_Succeed(string query, string[] expectedSuffixes)
    {
        var serviceClient = ImplementationProvider.GetTableServiceClient();

        using var tables = new TestTables(serviceClient, "A", "B", "C");

        var prefixedQuery = query.Replace("{prefix}", tables.Prefix);

        var result = serviceClient.Query(prefixedQuery);

        result.Select(t => t.Name).Should().Equal(expectedSuffixes.Select(tables.Name));
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Query_Tables_With_Interpolated_String_Should_Succeed()
    {
        var serviceClient = ImplementationProvider.GetTableServiceClient();

        using var tables = new TestTables(serviceClient, "A", "B", "C");

        var start = tables.Name("B");
        var end = tables.Name("D");
        FormattableString filter = $"TableName ge {start} and TableName lt {end}";

        var result = serviceClient.Query(filter);

        result.Select(t => t.Name).Should().Equal(tables.Name("B"), tables.Name("C"));
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task Query_Tables_Should_Return_Names_In_Case_Insensitive_Order()
    {
        var serviceClient = ImplementationProvider.GetTableServiceClient();

        // Ordinal order would put "B" (0x42) before "a" (0x61).
        using var tables = new TestTables(serviceClient, "B", "a");

        // Use a prefix range to avoid Azure's mixed-case OR filter bug.
        // https://github.com/spotflow-io/in-memory-azure-test-sdk/issues/86
        var filter = $"TableName ge '{tables.Prefix}' and TableName lt '{tables.Prefix}z'";
        var result = serviceClient.Query(filter);

        result.Select(t => t.Name).Should().Equal(tables.Name("a"), tables.Name("B"));
        var asyncNames = await serviceClient.QueryAsync(filter).Select(t => t.Name).ToListAsync();
        asyncNames.Should().Equal(tables.Name("a"), tables.Name("B"));
    }

    [TestMethod]
    public async Task Query_Should_Return_Only_Existing_Tables_In_The_Account_In_Case_Insensitive_Name_Order()
    {
        var provider = new InMemoryStorageProvider();
        var client = CreateServiceClient(provider);
        var otherClient = CreateServiceClient(provider);

        otherClient.CreateTable("Other");
        client.Query().Should().BeEmpty();
        (await client.QueryAsync().ToListAsync()).Should().BeEmpty();

        const string lowerCaseName = "alpha";
        const string upperCaseName = "Zulu";
        const string deletedName = "Deleted";
        client.CreateTable(lowerCaseName);
        client.CreateTable(upperCaseName);
        client.CreateTable(deletedName);
        client.DeleteTable(deletedName);

        client.Query().Select(table => table.Name).Should().Equal(lowerCaseName, upperCaseName);
        var asyncNames = await client.QueryAsync().Select(table => table.Name).ToListAsync();
        asyncNames.Should().Equal(lowerCaseName, upperCaseName);
    }

    [TestMethod]
    [DataRow(FilterKind.OData)]
    [DataRow(FilterKind.Interpolated)]
    [DataRow(FilterKind.Linq)]
    public async Task Query_With_Filter_Should_Return_Matching_Tables_In_Pages(FilterKind filterKind)
    {
        var client = CreateServiceClient();

        const string start = "t2026";
        const string end = "t2027";
        var secondName = $"{start}B";
        var thirdName = $"{start}C";
        foreach (var name in new[] { thirdName, end, start, "t2025", secondName })
        {
            client.CreateTable(name);
        }

        const int maxPerPage = 2;
        const int pageSizeHint = 3;
        var textFilter = $"(TableName ge '{start}') and (TableName lt '{end}')";
        FormattableString filter = $"(TableName ge {start}) and (TableName lt {end})";

        var (syncQuery, asyncQuery) = filterKind switch
        {
            FilterKind.OData => (client.Query(textFilter, maxPerPage), client.QueryAsync(textFilter, maxPerPage)),
            FilterKind.Interpolated => (client.Query(filter, maxPerPage), client.QueryAsync(filter, maxPerPage)),
            FilterKind.Linq => (
                client.Query(t => t.Name.CompareTo(start) >= 0 && t.Name.CompareTo(end) < 0, maxPerPage),
                client.QueryAsync(t => t.Name.CompareTo(start) >= 0 && t.Name.CompareTo(end) < 0, maxPerPage)),
            _ => throw new ArgumentOutOfRangeException(nameof(filterKind))
        };

        var syncPages = syncQuery.AsPages(pageSizeHint: pageSizeHint).ToList();
        var asyncPages = await asyncQuery.AsPages(pageSizeHint: pageSizeHint).ToListAsync();
        assertPages(syncPages);
        assertPages(asyncPages);

        var resumedSyncPage = syncQuery.AsPages(syncPages[0].ContinuationToken, pageSizeHint).Single();
        var resumedAsyncPage = await asyncQuery.AsPages(asyncPages[0].ContinuationToken, pageSizeHint).SingleAsync();
        resumedSyncPage.Values.Select(table => table.Name).Should().Equal(thirdName);
        resumedAsyncPage.Values.Select(table => table.Name).Should().Equal(thirdName);

        client.DeleteTable(start);
        var pageAfterDelete = client.Query(textFilter, maxPerPage).AsPages(syncPages[0].ContinuationToken).Single();
        pageAfterDelete.Values.Select(table => table.Name).Should().Equal(thirdName);

        // Azure compares tokens it did not issue as raw, case-insensitive names.
        var rawTokenPage = client.Query(textFilter, maxPerPage).AsPages(thirdName.ToUpperInvariant()).Single();
        rawTokenPage.Values.Select(table => table.Name).Should().Equal(thirdName);

        void assertPages(IReadOnlyList<Page<TableItem>> pages)
        {
            pages.Should().HaveCount(2);
            pages[0].Values.Select(table => table.Name).Should().Equal(start, secondName);
            pages[0].ContinuationToken.Should().NotBeNullOrEmpty();
            pages[1].Values.Select(table => table.Name).Should().Equal(thirdName);
            pages[1].ContinuationToken.Should().BeNull();
        }
    }

    [TestMethod]
    public void Query_With_Canceled_Token_Should_Throw()
    {
        var client = CreateServiceClient();
        using var cancellationTokenSource = new CancellationTokenSource();
        cancellationTokenSource.Cancel();

        var syncAct = () => client.Query(cancellationToken: cancellationTokenSource.Token);
        var asyncAct = () => client.QueryAsync(cancellationToken: cancellationTokenSource.Token);

        syncAct.Should().Throw<OperationCanceledException>();
        asyncAct.Should().Throw<OperationCanceledException>();
    }

    public enum FilterKind
    {
        OData,
        Interpolated,
        Linq
    }

    private static InMemoryTableServiceClient CreateServiceClient(InMemoryStorageProvider? provider = null)
    {
        var account = (provider ?? new InMemoryStorageProvider()).AddAccount();
        return InMemoryTableServiceClient.FromAccount(account);
    }

    // Real Azure accounts are shared between runs, so each test uses a unique name prefix and deletes its tables.
    private sealed class TestTables : IDisposable
    {
        private readonly TableServiceClient _client;
        private readonly List<string> _names = [];

        public TestTables(TableServiceClient client, params string[] suffixes)
        {
            _client = client;
            Prefix = $"t{Guid.NewGuid():N}";

            try
            {
                foreach (var suffix in suffixes)
                {
                    // Track the name before creating it: a create can succeed in Azure even when its response is lost.
                    _names.Add(Name(suffix));
                    client.CreateTable(Name(suffix));
                }
            }
            catch (Exception createFailure)
            {
                var deleteFailures = DeleteTables();

                if (deleteFailures.Count == 0)
                {
                    throw;
                }

                throw new AggregateException([createFailure, .. deleteFailures]);
            }
        }

        public string Prefix { get; }

        public string Name(string suffix) => Prefix + suffix;

        public void Dispose()
        {
            var deleteFailures = DeleteTables();

            if (deleteFailures.Count > 0)
            {
                throw new AggregateException(deleteFailures);
            }
        }

        private List<Exception> DeleteTables()
        {
            var failures = new List<Exception>();

            foreach (var name in _names)
            {
                try
                {
                    _client.DeleteTable(name);
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    // The table was never created, or is already gone.
                }
                catch (Exception ex)
                {
                    failures.Add(ex);
                }
            }

            _names.Clear();
            return failures;
        }
    }
}

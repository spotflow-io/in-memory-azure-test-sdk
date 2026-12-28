using Azure;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;

using Spotflow.InMemory.Azure.Storage;
using Spotflow.InMemory.Azure.Storage.Resources;
using Spotflow.InMemory.Azure.Storage.Tables;

using Tests.Utils;

namespace Tests.Storage.Tables;

[TestClass]
public class TableServiceClientTests
{
    [TestMethod]
    public void Constructor_With_Connection_String_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var connectionString = account.GetConnectionString();

        var client = new InMemoryTableServiceClient(connectionString, provider);

        AssertClientProperties(client, account);
    }

    [TestMethod]
    public void Constructor_With_Uri_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var client = new InMemoryTableServiceClient(account.TableServiceUri, provider);

        AssertClientProperties(client, account);
    }

    [TestMethod]
    public void Construct_From_Account_Should_Succeed()
    {
        var account = new InMemoryStorageProvider().AddAccount();

        var client = InMemoryTableServiceClient.FromAccount(account);

        AssertClientProperties(client, account);
    }

    [TestMethod]
    public void Service_Uri_Should_End_With_Slash()
    {
        var connectionString = "AccountName=test1;AccountKey=dGVzdHRlc3Q=;";
        var provider = new InMemoryStorageProvider();

        var realTableServiceClient = new TableServiceClient(connectionString);
        realTableServiceClient.Uri.ToString().Should().Be("https://test1.table.core.windows.net/");

        var inMemoryTableServiceClient = new InMemoryTableServiceClient(connectionString, provider);
        inMemoryTableServiceClient.Uri.ToString().Should().Be("https://test1.table.storage.in-memory.example.com/");

    }

    [TestMethod]
    public async Task Create_Table_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var serviceClient = new InMemoryTableServiceClient(account.TableServiceUri, provider);

        await serviceClient.CreateTableAsync("table-1");
        serviceClient.CreateTable("table-2");

        await serviceClient.CreateTableIfNotExistsAsync("table-3");
        serviceClient.CreateTableIfNotExists("table-4");

        var table1Client = serviceClient.GetTableClient("table-1");
        var table2Client = serviceClient.GetTableClient("table-2");
        var table3Client = serviceClient.GetTableClient("table-3");
        var table4Client = serviceClient.GetTableClient("table-4");

        table1Client.Query<TableEntity>().Count().Should().Be(0);
        table2Client.Query<TableEntity>().Count().Should().Be(0);
        table3Client.Query<TableEntity>().Count().Should().Be(0);
        table4Client.Query<TableEntity>().Count().Should().Be(0);

        var act1 = () => serviceClient.CreateTableAsync("table-1");
        var act2 = () => serviceClient.CreateTable("table-2");
        var act3 = () => serviceClient.CreateTableIfNotExistsAsync("table-3");
        var act4 = () => serviceClient.CreateTableIfNotExists("table-4");

        await act1.Should().ThrowAsync<RequestFailedException>().WithMessage("Table 'table-1' already exists in account '*'.");
        act2.Should().Throw<RequestFailedException>().WithMessage("Table 'table-2' already exists in account '*'.");
        await act3.Should().NotThrowAsync();
        act4.Should().NotThrow();
    }

    [TestMethod]
    public async Task Delete_Table_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var serviceClient = new InMemoryTableServiceClient(account.TableServiceUri, provider);

        await serviceClient.CreateTableAsync("table-1");
        await serviceClient.CreateTableAsync("table-2");

        serviceClient.DeleteTable("table-1");
        await serviceClient.DeleteTableAsync("table-2");

        var act1 = () => serviceClient.DeleteTable("table-1");
        var act2 = () => serviceClient.DeleteTableAsync("table-2");

        var syncException = act1.Should().Throw<RequestFailedException>().Which;
        var asyncException = (await act2.Should().ThrowAsync<RequestFailedException>()).Which;

        syncException.Status.Should().Be(404);
        syncException.ErrorCode.Should().Be(TableErrorCode.TableNotFound.ToString());
        asyncException.Status.Should().Be(404);
        asyncException.ErrorCode.Should().Be(TableErrorCode.TableNotFound.ToString());
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Table_Name_Should_Be_Case_Insensitive_But_Preserve_Original_Case()
    {
        var serviceClient = ImplementationProvider.GetTableServiceClient();

        using var tables = new TestTables(serviceClient, "Orders");

        var originalName = tables.Name("Orders");
        var otherCaseName = tables.Name("orders");

        // Creating a table whose name differs only by case is a conflict.
        var act = () => serviceClient.CreateTable(otherCaseName);

        var exception = act.Should().Throw<RequestFailedException>().Which;

        exception.Status.Should().Be(409);
        exception.ErrorCode.Should().Be(TableErrorCode.TableAlreadyExists.ToString());

        // CreateTableIfNotExists finds the existing table, but returns the name as requested, not as stored.
        serviceClient.CreateTableIfNotExists(otherCaseName).Value.Name.Should().Be(otherCaseName);

        // Both names refer to the same table: an entity added through one can be read through the other.
        serviceClient.GetTableClient(otherCaseName).AddEntity(new TableEntity("pk", "rk"));
        serviceClient.GetTableClient(originalName).GetEntity<TableEntity>("pk", "rk").Value.RowKey.Should().Be("rk");

        // The filter matches every table created by this test. Only one is listed, under its original name.
        var filter = $"TableName ge '{tables.Prefix}' and TableName lt '{tables.Prefix}z'";

        serviceClient.Query(filter).Select(t => t.Name).Should().Equal(originalName);

        // Deleting by the other name removes the original table.
        serviceClient.DeleteTable(otherCaseName);

        serviceClient.Query(filter).Should().BeEmpty();
    }

    private static void AssertClientProperties(InMemoryTableServiceClient client, InMemoryStorageAccount account)
    {
        client.Uri.Should().Be(account.TableServiceUri);
        client.AccountName.Should().Be(account.Name);
    }
}

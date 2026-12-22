using System.Runtime.InteropServices;

using Azure;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;

using Microsoft.Extensions.Time.Testing;

using Spotflow.InMemory.Azure.Storage;
using Spotflow.InMemory.Azure.Storage.Resources;
using Spotflow.InMemory.Azure.Storage.Tables;

using Tests.Utils;

namespace Tests.Storage.Tables;

[TestClass]
public class TableClientTests
{
    private class CustomEntity : ITableEntity
    {
        public required string PartitionKey { get; set; }
        public required string RowKey { get; set; }
        public DateTimeOffset? Timestamp { get; set; }
        public ETag ETag { get; set; }
        public DateTimeOffset? CustomProperty2 { get; set; }
        public long? CustomProperty3 { get; set; }
        public int CustomProperty1 { get; set; }
        public byte[]? CustomPropertyBytes { get; set; }
        public BinaryData? CustomPropertyData { get; set; }
    }

    [TestMethod]
    public void Constructor_With_Connection_String_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var connectionString = account.GetConnectionString();

        var client = new InMemoryTableClient(connectionString, "test", provider);

        AssertClientProperties(client, "test", account);
    }

    [TestMethod]
    public void Constructor_With_Uri_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var client = new InMemoryTableClient(account.GetTableSasUri("test"), provider);

        AssertClientProperties(client, "test", account);
    }

    [TestMethod]
    public void Constructor_With_Uri_Without_Table_Should_Fail()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var act = () => new InMemoryTableClient(account.TableServiceUri, provider);

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("Table name must be specified when creating a table client.");
    }

    [TestMethod]
    public void Construct_From_Account_Should_Succeed()
    {
        var account = new InMemoryStorageProvider().AddAccount();

        var client = InMemoryTableClient.FromAccount(account, "test");

        AssertClientProperties(client, "test", account);
    }

    private static void AssertClientProperties(InMemoryTableClient client, string expectedTableName, InMemoryStorageAccount account)
    {
        var expectedUri = new Uri(account.TableServiceUri, expectedTableName);

        client.Uri.Should().Be(expectedUri);
        client.AccountName.Should().Be(account.Name);
        client.Name.Should().Be(expectedTableName);
    }


    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(false, DisplayName = "Missing table")]
    [DataRow(true, DisplayName = "Missing row")]
    public void GetEntity_Should_Distinguish_Missing_Table_From_Missing_Row(bool tableExists)
    {
        var tableClient = ImplementationProvider.GetTableClient(tableExists ? null : $"t{Guid.NewGuid():N}");

        var partitionKey = Guid.NewGuid().ToString();

        if (tableExists)
        {
            tableClient.CreateIfNotExists();
        }

        var act = () => tableClient.GetEntity<TableEntity>(partitionKey, "rk");

        var exception = act.Should().Throw<RequestFailedException>().Which;

        exception.Status.Should().Be(404);
        var expectedErrorCode = tableExists ? TableErrorCode.ResourceNotFound : TableErrorCode.TableNotFound;
        exception.ErrorCode.Should().Be(expectedErrorCode.ToString());
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void AddEntity_Should_Create_Entity()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity = new TableEntity(partitionKey, "rk") { ["TestProperty"] = 42 };

        tableClient.AddEntity(entity);

        var fetchedEntity = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        fetchedEntity.GetInt32("TestProperty").Should().Be(42);

        var explicitlyQuotedETag = new ETag(fetchedEntity.ETag.ToString("H"));

        explicitlyQuotedETag.Should().Be(fetchedEntity.ETag);

    }

    [TestMethod]
    public void AddEntity_Should_Create_Entity_And_Set_Timestamp()
    {
        var timeProvider = new FakeTimeProvider();

        var account = new InMemoryStorageProvider(timeProvider: timeProvider).AddAccount();

        var tableClient = InMemoryTableClient.FromAccount(account, "TestTable");

        tableClient.Create();

        var entity = new TableEntity("pk", "rk") { ["TestProperty"] = 42 };

        tableClient.AddEntity(entity);

        var fetchedEntity = tableClient.GetEntity<TableEntity>("pk", "rk").Value;

        fetchedEntity.GetInt32("TestProperty").Should().Be(42);
        fetchedEntity.ETag.ToString().Should().NotBeNullOrWhiteSpace();
        fetchedEntity.Timestamp.Should().Be(timeProvider.GetUtcNow());
    }

    [TestMethod]
    public void AddEntity_Should_Store_A_Snapshot_Of_The_Input()
    {
        var timeProvider = new FakeTimeProvider();

        var account = new InMemoryStorageProvider(timeProvider: timeProvider).AddAccount();

        var tableClient = InMemoryTableClient.FromAccount(account, "TestTable");

        tableClient.Create();

        var originalTimestamp = timeProvider.GetUtcNow().AddMinutes(-1);
        var originalETag = new ETag("original");
        var entity = new TableEntity("pk", "rk")
        {
            ["TestProperty"] = 42,
            ETag = originalETag,
            Timestamp = originalTimestamp
        };
        var originalValue = entity.GetInt32("TestProperty");

        var addResponse = tableClient.AddEntity(entity);
        var eTag = addResponse.Headers.ETag;

        eTag.Should().NotBeNull();
        entity.ETag.Should().Be(originalETag);
        entity.Timestamp.Should().Be(originalTimestamp);

        entity["TestProperty"] = 43;

        var fetchedEntity = tableClient.GetEntity<TableEntity>(entity.PartitionKey, entity.RowKey).Value;

        fetchedEntity.GetInt32("TestProperty").Should().Be(originalValue);
        fetchedEntity.ETag.Should().Be(eTag!.Value);
        fetchedEntity.Timestamp.Should().Be(timeProvider.GetUtcNow());
    }

    [TestMethod]
    [DataRow(false, DisplayName = "GetEntity")]
    [DataRow(true, DisplayName = "Query")]
    public void Read_TableEntity_Should_Return_An_Independent_Snapshot(bool useQuery)
    {
        var timeProvider = new FakeTimeProvider();

        var account = new InMemoryStorageProvider(timeProvider: timeProvider).AddAccount();

        var tableClient = InMemoryTableClient.FromAccount(account, "TestTable");

        tableClient.Create();

        var entity = new TableEntity("pk", "rk") { ["TestProperty"] = 42 };
        var originalValue = entity.GetInt32("TestProperty");

        var addResponse = tableClient.AddEntity(entity);
        var eTag = addResponse.Headers.ETag;

        eTag.Should().NotBeNull();

        var readEntity = useQuery
            ? tableClient.Query<TableEntity>().Single()
            : tableClient.GetEntity<TableEntity>(entity.PartitionKey, entity.RowKey).Value;

        readEntity["TestProperty"] = 43;
        readEntity.ETag = new ETag("changed");
        readEntity.Timestamp = timeProvider.GetUtcNow().AddMinutes(1);

        var fetchedEntity = tableClient.GetEntity<TableEntity>(entity.PartitionKey, entity.RowKey).Value;

        fetchedEntity.GetInt32("TestProperty").Should().Be(originalValue);
        fetchedEntity.ETag.Should().Be(eTag!.Value);
        fetchedEntity.Timestamp.Should().Be(timeProvider.GetUtcNow());
    }

    [TestMethod]
    [DataRow(false, null, DisplayName = "Add TableEntity")]
    [DataRow(false, TableUpdateMode.Merge, DisplayName = "Merge TableEntity")]
    [DataRow(false, TableUpdateMode.Replace, DisplayName = "Replace TableEntity")]
    [DataRow(true, null, DisplayName = "Add typed entity")]
    public void Write_Should_Copy_Binary_Properties(bool useTypedEntity, TableUpdateMode? updateMode)
    {
        var account = new InMemoryStorageProvider().AddAccount();

        var tableClient = InMemoryTableClient.FromAccount(account, "TestTable");

        tableClient.Create();

        var partitionKey = "pk";
        byte[] bytes = [1, 2];
        byte[] data = [3, 4];
        var expectedBytes = bytes.ToArray();
        var expectedData = data.ToArray();
        var binaryData = new BinaryData(data, "application/octet-stream");

        ITableEntity entity = useTypedEntity
            ? new CustomEntity
            {
                PartitionKey = partitionKey,
                RowKey = "rk",
                CustomPropertyBytes = bytes,
                CustomPropertyData = binaryData
            }
            : new TableEntity(partitionKey, "rk")
            {
                [nameof(CustomEntity.CustomPropertyBytes)] = bytes,
                [nameof(CustomEntity.CustomPropertyData)] = binaryData
            };

        if (updateMode is { } mode)
        {
            tableClient.AddEntity(new TableEntity(entity.PartitionKey, entity.RowKey));
            tableClient.UpdateEntity(entity, ETag.All, mode);
        }
        else
        {
            tableClient.AddEntity(entity);
        }

        bytes[0]++;
        data[0]++;

        var fetchedEntity = tableClient.GetEntity<CustomEntity>(entity.PartitionKey, entity.RowKey).Value;

        fetchedEntity.CustomPropertyBytes.Should().Equal(expectedBytes);
        fetchedEntity.CustomPropertyData!.ToArray().Should().Equal(expectedData);
        fetchedEntity.CustomPropertyData.MediaType.Should().Be(binaryData.MediaType);
    }

    [TestMethod]
    [DataRow(false, DisplayName = "TableEntity")]
    [DataRow(true, DisplayName = "Typed entity")]
    public void Read_Should_Copy_Binary_Properties(bool useTypedEntity)
    {
        var account = new InMemoryStorageProvider().AddAccount();

        var tableClient = InMemoryTableClient.FromAccount(account, "TestTable");

        tableClient.Create();

        byte[] expectedBytes = [1, 2];
        byte[] expectedData = [3, 4];
        var entity = new TableEntity("pk", "rk")
        {
            [nameof(CustomEntity.CustomPropertyBytes)] = expectedBytes.ToArray(),
            [nameof(CustomEntity.CustomPropertyData)] = new BinaryData(expectedData.ToArray())
        };

        tableClient.AddEntity(entity);

        byte[] bytes;
        BinaryData data;

        if (useTypedEntity)
        {
            var readEntity = tableClient.GetEntity<CustomEntity>(entity.PartitionKey, entity.RowKey).Value;
            bytes = readEntity.CustomPropertyBytes!;
            data = readEntity.CustomPropertyData!;
        }
        else
        {
            var readEntity = tableClient.GetEntity<TableEntity>(entity.PartitionKey, entity.RowKey).Value;
            bytes = readEntity.GetBinary(nameof(CustomEntity.CustomPropertyBytes));
            data = readEntity.GetBinaryData(nameof(CustomEntity.CustomPropertyData));
        }

        bytes[0]++;
        MemoryMarshal.AsMemory(data.ToMemory()).Span[0]++;

        var fetchedEntity = tableClient.GetEntity<CustomEntity>(entity.PartitionKey, entity.RowKey).Value;

        fetchedEntity.CustomPropertyBytes.Should().Equal(expectedBytes);
        fetchedEntity.CustomPropertyData!.ToArray().Should().Equal(expectedData);
    }


    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void AddEntity_For_Existing_Entity_Should_Fail()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity = new TableEntity(partitionKey, "rk");

        tableClient.AddEntity(entity);

        var act = () => tableClient.AddEntity(entity);

        var exception = act.Should().Throw<RequestFailedException>().Which;

        exception.Status.Should().Be(409);
        exception.ErrorCode.Should().Be("EntityAlreadyExists");

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Delete_Existing_Entity_Should_Succeed()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity = new TableEntity(partitionKey, "rk");

        tableClient.AddEntity(entity);

        tableClient.Query<TableEntity>(e => e.PartitionKey == partitionKey).Should().ContainSingle(e => e.RowKey == "rk");

        tableClient.DeleteEntity(partitionKey, "rk");

        tableClient.Query<TableEntity>(e => e.PartitionKey == partitionKey).Should().BeEmpty();

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Delete_Missing_Entity_Without_ETag_Should_Succeed()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        tableClient.DeleteEntity(partitionKey, "rk");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Delete_Missing_Entity_With_ETag_Should_Not_Fail()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var eTag = new ETag("W/\"datetime'2024-06-19T14%3A29%3A09.5839429Z'\"");

        var response = tableClient.DeleteEntity(partitionKey, "rk", ifMatch: eTag);

        response.Status.Should().Be(404);

    }


    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Upsert_Existing_Entity_With_Merge_Should_Succeed()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity1 = new TableEntity(partitionKey, "rk") { ["TestProperty1"] = 11, ["TestProperty2"] = 12 };
        var entity2 = new TableEntity(partitionKey, "rk") { ["TestProperty1"] = 21, ["TestProperty3"] = 23 };

        tableClient.UpsertEntity(entity1, TableUpdateMode.Merge);
        tableClient.UpsertEntity(entity2, TableUpdateMode.Merge);

        var fetchedEntity = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        fetchedEntity.GetInt32("TestProperty1").Should().Be(21);
        fetchedEntity.GetInt32("TestProperty2").Should().Be(12);
        fetchedEntity.GetInt32("TestProperty3").Should().Be(23);

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(false, false, DisplayName = "Update TableEntity")]
    [DataRow(true, false, DisplayName = "Upsert TableEntity")]
    [DataRow(false, true, DisplayName = "Update typed entity")]
    public void Merge_With_Null_Property_Should_Keep_Existing_Value(bool isUpsert, bool useTypedEntity)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        tableClient.AddEntity(new TableEntity(partitionKey, "rk") { ["CustomProperty1"] = 11, ["CustomProperty3"] = 13L });

        ITableEntity entity = useTypedEntity
            ? new CustomEntity { PartitionKey = partitionKey, RowKey = "rk", CustomProperty1 = 21, CustomProperty3 = null }
            : new TableEntity(partitionKey, "rk") { ["CustomProperty1"] = 21, ["CustomProperty3"] = null };

        if (isUpsert)
        {
            tableClient.UpsertEntity(entity, TableUpdateMode.Merge);
        }
        else
        {
            tableClient.UpdateEntity(entity, ETag.All, TableUpdateMode.Merge);
        }

        var fetchedEntity = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        fetchedEntity.GetInt32("CustomProperty1").Should().Be(21);
        fetchedEntity.GetInt64("CustomProperty3").Should().Be(13);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(false, DisplayName = "Add")]
    [DataRow(true, DisplayName = "Replace")]
    public void Null_Property_Should_Not_Be_Stored(bool replaceExisting)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity = new TableEntity(partitionKey, "rk") { ["TestProperty"] = null };

        if (replaceExisting)
        {
            tableClient.AddEntity(new TableEntity(partitionKey, "rk") { ["TestProperty"] = 42 });
            tableClient.UpdateEntity(entity, ETag.All, TableUpdateMode.Replace);
        }
        else
        {
            tableClient.AddEntity(entity);
        }

        var fetchedEntity = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        fetchedEntity.ContainsKey("TestProperty").Should().BeFalse();
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Upsert_Existing_Entity_With_Replace_ShouldSucceed()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity1 = new TableEntity(partitionKey, "rk") { ["TestProperty1"] = 11, ["TestProperty2"] = 12 };
        var entity2 = new TableEntity(partitionKey, "rk") { ["TestProperty1"] = 21, ["TestProperty3"] = 23 };

        tableClient.UpsertEntity(entity1, TableUpdateMode.Replace);
        tableClient.UpsertEntity(entity2, TableUpdateMode.Replace);

        var fetchedEntity = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        fetchedEntity.GetInt32("TestProperty1").Should().Be(21);
        fetchedEntity.GetInt32("TestProperty2").Should().BeNull();
        fetchedEntity.GetInt32("TestProperty3").Should().Be(23);

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(TableUpdateMode.Replace, DisplayName = "Replace")]
    [DataRow(TableUpdateMode.Merge, DisplayName = "Merge")]
    public void Upsert_New_Entity_Should_Succeed(TableUpdateMode updateMode)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity = new TableEntity(partitionKey, "rk") { ["TestProperty"] = 42 };

        tableClient.UpsertEntity(entity, updateMode);

        var fetchedEntity = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        fetchedEntity.ETag.ToString().Should().NotBeNullOrWhiteSpace();
        fetchedEntity.GetInt32("TestProperty").Should().Be(42);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(TableUpdateMode.Replace, DisplayName = "Replace")]
    [DataRow(TableUpdateMode.Merge, DisplayName = "Merge")]
    public void UpsertEntity_Of_Custom_Type_Should_Succeed(TableUpdateMode updateMode)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var now = DateTimeOffset.UtcNow;

        var partitionKey = Guid.NewGuid().ToString();

        var entity = new CustomEntity
        {
            PartitionKey = partitionKey,
            RowKey = "rk",
            CustomProperty1 = 42,
            CustomProperty2 = now,
            CustomProperty3 = 4242
        };

        tableClient.UpsertEntity(entity, updateMode);

        var fetchedEntity = tableClient.GetEntity<CustomEntity>(partitionKey, "rk").Value;

        fetchedEntity.ETag.ToString().Should().NotBeNullOrWhiteSpace();
        fetchedEntity.CustomProperty1.Should().Be(42);
        fetchedEntity.CustomProperty2.Should().Be(now);
        fetchedEntity.CustomProperty3.Should().Be(4242);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(TableUpdateMode.Replace, DisplayName = "Replace")]
    [DataRow(TableUpdateMode.Merge, DisplayName = "Merge")]
    public void UpsertEntity_Should_Change_ETag(TableUpdateMode updateMode)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity1 = new TableEntity(partitionKey, "rk") { ["TestProperty"] = 42 };

        tableClient.AddEntity(entity1);

        var entity2 = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        entity2["TestProperty"] = 43;

        tableClient.UpsertEntity(entity2, updateMode);

        var entity3 = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        entity3.GetInt32("TestProperty").Should().Be(43);
        entity3.ETag.Should().NotBe(entity2.ETag);

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(TableUpdateMode.Replace, DisplayName = "Replace")]
    [DataRow(TableUpdateMode.Merge, DisplayName = "Merge")]
    public void UpsertEntity_For_Existing_Entity_Without_ETag_Should_Succeeed(TableUpdateMode updateMode)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity1 = new TableEntity(partitionKey, "rk");
        var entity2 = new TableEntity(partitionKey, "rk");

        tableClient.UpsertEntity(entity1, updateMode);
        tableClient.UpsertEntity(entity2, updateMode);

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(TableUpdateMode.Replace, DisplayName = "Replace")]
    [DataRow(TableUpdateMode.Merge, DisplayName = "Merge")]
    public void UpsertEntity_For_Existing_Entity_With_Different_ETag_Should_Succeed(TableUpdateMode updateMode)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();



        var eTag = new ETag("W/\"datetime'2024-06-19T14%3A29%3A09.5839429Z'\"");

        var entity1 = new TableEntity(partitionKey, "rk");
        var entity2 = new TableEntity(partitionKey, "rk") { ETag = eTag, ["test"] = 42 };

        var act1 = () => tableClient.UpsertEntity(entity1, updateMode);

        act1.Should().NotThrow();

        // ETag should be ignored by the service
        // https://learn.microsoft.com/en-us/rest/api/storageservices/insert-or-replace-entity#remarks

        var act2 = () => tableClient.UpsertEntity(entity2, updateMode);

        act2.Should().NotThrow();

        tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value.GetInt32("test").Should().Be(42);

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(TableUpdateMode.Replace, DisplayName = "Replace")]
    [DataRow(TableUpdateMode.Merge, DisplayName = "Merge")]
    public void UpsertEntity_For_Missing_Entity_With_ETag_Should_Succeed(TableUpdateMode updateMode)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var eTag = new ETag("W/\"datetime'2024-06-19T14%3A29%3A09.5839429Z'\"");

        var entity = new TableEntity(partitionKey, "rk") { ETag = eTag };

        var act = () => tableClient.UpsertEntity(entity, updateMode); // ETag should be ignored by the service.

        act.Should().NotThrow();

        tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value.Should().NotBeNull();

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(TableUpdateMode.Replace, DisplayName = "Replace")]
    [DataRow(TableUpdateMode.Merge, DisplayName = "Merge")]
    public void UpdateEntity_For_Existing_Entity_Should_Succeed(TableUpdateMode updateMode)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKey = Guid.NewGuid().ToString();

        var entity = new TableEntity(partitionKey, "rk") { ["property1"] = 41 };

        var addResponse = tableClient.AddEntity(entity);

        var eTagBeforeUpdate = addResponse.Headers.ETag;

        eTagBeforeUpdate.Should().NotBeNull();

        entity["property1"] = 42;

        var updateResponse = tableClient.UpdateEntity(entity, eTagBeforeUpdate!.Value, updateMode);

        var eTagAfterUpdate = updateResponse.Headers.ETag;

        eTagAfterUpdate.Should().NotBeNull();
        eTagAfterUpdate.Should().NotBe(eTagBeforeUpdate);

        var fetchedEntity = tableClient.GetEntity<TableEntity>(partitionKey, "rk").Value;

        fetchedEntity.GetInt32("property1").Should().Be(42);

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(TableUpdateMode.Replace, false, DisplayName = "Replace in missing table")]
    [DataRow(TableUpdateMode.Merge, false, DisplayName = "Merge in missing table")]
    [DataRow(TableUpdateMode.Replace, true, DisplayName = "Replace missing row")]
    [DataRow(TableUpdateMode.Merge, true, DisplayName = "Merge missing row")]
    public void UpdateEntity_Should_Distinguish_Missing_Table_From_Missing_Row(TableUpdateMode updateMode, bool tableExists)
    {
        var tableClient = ImplementationProvider.GetTableClient(tableExists ? null : $"t{Guid.NewGuid():N}");

        if (tableExists)
        {
            tableClient.CreateIfNotExists();
        }

        var partitionKey = Guid.NewGuid().ToString();

        var eTag = new ETag("W/\"datetime'2024-06-19T14%3A29%3A09.5839429Z'\"");

        var entity = new TableEntity(partitionKey, "rk") { ETag = eTag };

        var act = () => tableClient.UpdateEntity(entity, entity.ETag, updateMode);

        var exception = act.Should().Throw<RequestFailedException>().Which;

        exception.Status.Should().Be(404);
        var expectedErrorCode = tableExists ? TableErrorCode.ResourceNotFound : TableErrorCode.TableNotFound;
        exception.ErrorCode.Should().Be(expectedErrorCode.ToString());
    }
}

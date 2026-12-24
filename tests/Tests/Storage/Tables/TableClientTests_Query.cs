using Azure.Data.Tables;

using Microsoft.Extensions.Logging.Abstractions;

using Spotflow.InMemory.Azure.Storage.Tables.Internals;

using Tests.Utils;

namespace Tests.Storage.Tables;

[TestClass]
public class TableClientTests_Query
{

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Query_Entities_With_Linq_Should_Succeed()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKeyPrefix = Guid.NewGuid().ToString();

        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk1"));
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk2"));
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_B", "rk1"));

        var entities = tableClient.Query<TableEntity>(e => e.PartitionKey == $"{partitionKeyPrefix}_A");

        entities.Should().HaveCount(2).And.OnlyContain(e => e.PartitionKey == $"{partitionKeyPrefix}_A");
    }


    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow("PartitionKey eq '{prefix}_A'", 2, DisplayName = "Range query for single condition on standard property.")]
    [DataRow("PartitionKey eq '{prefix}_A' and RowKey eq 'rk1'", 1, DisplayName = "Simple point query with some results.")]
    [DataRow("PartitionKey eq '{prefix}_C' and RowKey eq 'rk1'", 0, DisplayName = "Simple point query without results.")]
    [DataRow("PartitionKey eq '{prefix}_A' and (RowKey eq 'rk1' or RowKey eq 'rk2')", 2, DisplayName = "OR point query with all results.")]
    [DataRow("PartitionKey eq '{prefix}_A' and (RowKey eq 'rk1' or RowKey eq 'rk4')", 1, DisplayName = "OR point query with some results.")]
    [DataRow("PartitionKey eq '{prefix}_A' and (RowKey eq 'rk3' or RowKey eq 'rk4')", 0, DisplayName = "OR point query without results.")]
    [DataRow("PartitionKey eq '{prefix}_A' and customProperty1 eq 'test'", 1, DisplayName = "Range query on custom string property.")]
    [DataRow("PartitionKey eq '{prefix}_A' and customProperty2 eq 42", 1, DisplayName = "Range query on custom integer property.")]
    [DataRow("PartitionKey eq '{prefix}_B' and customProperty3 eq 42.42d", 1, DisplayName = "Range query on custom double property.")]
    [DataRow("PartitionKey eq '{prefix}_A' and RowKey ge 'rk1' and RowKey lt 'rk3'", 2, DisplayName = "Range query with RowKey range condition.")]
    [DataRow("PartitionKey eq '{prefix}_B' and customProperty4 eq guid'7d8a1f3e-4b2c-4d5e-8f6a-9b0c1d2e3f4a'", 1, DisplayName = "Range query on custom guid property.")]
    [DataRow("PartitionKey eq '{prefix}_A' and customProperty5 eq datetime'2024-06-15T12:00:00Z'", 1, DisplayName = "Range query on custom datetime property.")]
    [DataRow("PartitionKey eq '{prefix}_A' and customProperty1 ne 'other'", 1, DisplayName = "Range query with NE skips missing property.")]
    [DataRow("PartitionKey eq '{prefix}_A' and not (customProperty1 eq 'test')", 1, DisplayName = "Range query with NOT includes missing property.")]
    [DataRow("PartitionKey eq '{prefix}_B' and customProperty6 eq X'0A0B'", 1, DisplayName = "Range query on custom binary property.")]
    [DataRow("PartitionKey eq '{prefix}_B' and customProperty6 eq binary'0A0B'", 1, DisplayName = "Range query on custom binary property with long prefix.")]
    [DataRow("PartitionKey eq '{prefix}_A' and (customProperty1 eq 'guid' or customProperty1 eq 'test')", 1, DisplayName = "Range query with string ending like a typed literal prefix.")]
    [DataRow("PartitionKey eq '{prefix}_A' and TableName eq 'Orders'", 1, DisplayName = "Range query on custom property called TableName.")]
    [DataRow("PartitionKey eq '{prefix}_A' and TableName eq 'orders'", 0, DisplayName = "Range query on custom property called TableName in different case.")]
    public void Query_Entities_With_String_Should_Succeed(string query, int numberOfResults)
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKeyPrefix = Guid.NewGuid().ToString();

        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk1") { ["customProperty1"] = "test", ["customProperty5"] = new DateTimeOffset(2024, 6, 15, 12, 0, 0, TimeSpan.Zero) });
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk2") { ["customProperty2"] = 42, ["TableName"] = "Orders" });
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_B", "rk1") { ["customProperty3"] = 42.42d, ["customProperty4"] = new Guid("7d8a1f3e-4b2c-4d5e-8f6a-9b0c1d2e3f4a"), ["customProperty6"] = new byte[] { 0x0A, 0x0B } });

        var prefixedQuery = query.Replace("{prefix}", partitionKeyPrefix);

        var entities = tableClient.Query<TableEntity>(prefixedQuery);

        entities.Should().HaveCount(numberOfResults);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Query_Entities_Should_Resume_From_Next_Key_After_Deletes()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKeyPrefix = Guid.NewGuid().ToString();

        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_B", "rk1"));
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk4"));
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk2"));
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk3"));

        var filter = $"PartitionKey ge '{partitionKeyPrefix}_A' and PartitionKey le '{partitionKeyPrefix}_B'";

        var firstPage = tableClient.Query<TableEntity>(filter, maxPerPage: 1).AsPages().First();

        tableClient.DeleteEntity($"{partitionKeyPrefix}_A", "rk2");
        tableClient.DeleteEntity($"{partitionKeyPrefix}_A", "rk3");

        var remainingEntities = tableClient.Query<TableEntity>(filter).AsPages(firstPage.ContinuationToken).SelectMany(p => p.Values);

        firstPage.Values.Select(e => e.RowKey).Should().Equal("rk2");
        remainingEntities.Select(e => e.RowKey).Should().Equal("rk4", "rk1");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Query_Entities_With_Unrecognized_Token_Should_Resume_From_Raw_Key()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKeyPrefix = Guid.NewGuid().ToString();

        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk1"));
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_A", "rk3"));
        tableClient.AddEntity(new TableEntity($"{partitionKeyPrefix}_B", "rk2"));

        var filter = $"PartitionKey ge '{partitionKeyPrefix}_A' and PartitionKey le '{partitionKeyPrefix}_B'";

        var entities = tableClient.Query<TableEntity>(filter).AsPages($"{partitionKeyPrefix}_A rk2").SelectMany(p => p.Values);

        entities.Select(e => e.RowKey).Should().Equal("rk3", "rk2");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Query_Entities_Without_Results_Should_Return_Single_Empty_Page()
    {
        var tableClient = ImplementationProvider.GetTableClient();

        tableClient.CreateIfNotExists();

        var partitionKeyPrefix = Guid.NewGuid().ToString();

        var pages = tableClient.Query<TableEntity>(e => e.PartitionKey == partitionKeyPrefix).AsPages();

        pages.Should().ContainSingle().Which.Values.Should().BeEmpty();
    }

    [TestMethod]
    public void Query_Matcher_Operators_For_Strings_Should_Be_Correct()
    {
        var entity = InMemoryTableEntity.CreateNew(new TableEntity("pk", "rk") { ["customProperty"] = "2024-04-12" }, TimeProvider.System);

        static TextQueryFilterMatcher matcher(string query) => new(query, NullLoggerFactory.Instance);

        var lessThan_success = matcher("customProperty lt '2024-04-13'");
        var lessThan_fail = matcher("customProperty lt '2024-04-12'");
        var lessThan_undefined = matcher("customProperty lt 1");
        var lessThanOrEqual_success = matcher("customProperty le '2024-04-12'");
        var lessThanOrEqual_fail = matcher("customProperty le '2024-04-11'");
        var lessThanOrEqual_undefined = matcher("customProperty le 1");
        var greaterThan_success = matcher("customProperty gt '2024-04-11'");
        var greaterThan_fail = matcher("customProperty gt '2024-04-12'");
        var greaterThan_undefined = matcher("customProperty gt 20250412");
        var greaterThanOrEqual_success = matcher("customProperty ge '2024-04-12'");
        var greaterThanOrEqual_fail = matcher("customProperty ge '2024-04-13'");
        var greaterThanOrEqual_undefined = matcher("customProperty ge 20250412");
        var equal_success = matcher("customProperty eq '2024-04-12'");
        var equal_fail = matcher("customProperty eq '2024-04-11'");
        var equal_undefined = matcher("customProperty eq 20240412");
        var notEqual_success = matcher("customProperty ne '2024-04-11'");
        var notEqual_fail = matcher("customProperty ne '2024-04-12'");
        var notEqual_differentType = matcher("customProperty ne 20240412");

        lessThan_success.IsMatch(entity).Should().BeTrue();
        lessThan_fail.IsMatch(entity).Should().BeFalse();
        lessThan_undefined.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        lessThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_undefined.IsMatch(entity).Should().BeFalse();
        greaterThan_success.IsMatch(entity).Should().BeTrue();
        greaterThan_fail.IsMatch(entity).Should().BeFalse();
        greaterThan_undefined.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        greaterThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_undefined.IsMatch(entity).Should().BeFalse();
        equal_success.IsMatch(entity).Should().BeTrue();
        equal_fail.IsMatch(entity).Should().BeFalse();
        equal_undefined.IsMatch(entity).Should().BeFalse();
        notEqual_success.IsMatch(entity).Should().BeTrue();
        notEqual_fail.IsMatch(entity).Should().BeFalse();
        notEqual_differentType.IsMatch(entity).Should().BeTrue();
    }


    [TestMethod]
    public void Query_Matcher_Operators_For_Integers_Should_Be_Correct()
    {
        var entity = InMemoryTableEntity.CreateNew(new TableEntity("pk", "rk") { ["customProperty"] = 42 }, TimeProvider.System);

        static TextQueryFilterMatcher matcher(string query) => new(query, NullLoggerFactory.Instance);

        var lessThan_success = matcher("customProperty lt 43");
        var lessThan_fail = matcher("customProperty lt 42");
        var lessThan_undefined = matcher("customProperty lt '43'");
        var lessThanOrEqual_success = matcher("customProperty le 42");
        var lessThanOrEqual_fail = matcher("customProperty le 41");
        var lessThanOrEqual_undefined = matcher("customProperty le '42'");
        var greaterThan_success = matcher("customProperty gt 41");
        var greaterThan_fail = matcher("customProperty gt 42");
        var greaterThan_undefined = matcher("customProperty gt '41'");
        var greaterThanOrEqual_success = matcher("customProperty ge 42");
        var greaterThanOrEqual_fail = matcher("customProperty ge 43");
        var greaterThanOrEqual_undefined = matcher("customProperty ge '42'");
        var equal_success = matcher("customProperty eq 42");
        var equal_fail = matcher("customProperty eq 43");
        var equal_undefined = matcher("customProperty eq '42'");

        lessThan_success.IsMatch(entity).Should().BeTrue();
        lessThan_fail.IsMatch(entity).Should().BeFalse();
        lessThan_undefined.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        lessThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_undefined.IsMatch(entity).Should().BeFalse();
        greaterThan_success.IsMatch(entity).Should().BeTrue();
        greaterThan_fail.IsMatch(entity).Should().BeFalse();
        greaterThan_undefined.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        greaterThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_undefined.IsMatch(entity).Should().BeFalse();
        equal_success.IsMatch(entity).Should().BeTrue();
        equal_fail.IsMatch(entity).Should().BeFalse();
        equal_undefined.IsMatch(entity).Should().BeFalse();
    }


    [TestMethod]
    public void Query_Matcher_Operators_For_Doubles_Should_Be_Correct()
    {
        var entity = InMemoryTableEntity.CreateNew(new TableEntity("pk", "rk") { ["customProperty"] = 3.141 }, TimeProvider.System);

        static TextQueryFilterMatcher matcher(string query) => new(query, NullLoggerFactory.Instance);

        var lessThan_success = matcher("customProperty lt 3.15");
        var lessThan_fail = matcher("customProperty lt 3.14");
        var lessThan_undefined = matcher("customProperty lt '3.13'");
        var lessThanOrEqual_success = matcher("customProperty le 3.141");
        var lessThanOrEqual_fail = matcher("customProperty le 3.13");
        var lessThanOrEqual_undefined = matcher("customProperty le '3.14'");
        var greaterThan_success = matcher("customProperty gt 3.13");
        var greaterThan_fail = matcher("customProperty gt 3.142");
        var greaterThan_undefined = matcher("customProperty gt '3.13'");
        var greaterThanOrEqual_success = matcher("customProperty ge 3.14");
        var greaterThanOrEqual_fail = matcher("customProperty ge 3.15");
        var greaterThanOrEqual_undefined = matcher("customProperty ge '3.14'");
        var equal_success = matcher("customProperty eq 3.141");
        var equal_fail = matcher("customProperty eq 3.15");
        var equal_undefined = matcher("customProperty eq '3.141'");

        lessThan_success.IsMatch(entity).Should().BeTrue();
        lessThan_fail.IsMatch(entity).Should().BeFalse();
        lessThan_undefined.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        lessThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_undefined.IsMatch(entity).Should().BeFalse();
        greaterThan_success.IsMatch(entity).Should().BeTrue();
        greaterThan_fail.IsMatch(entity).Should().BeFalse();
        greaterThan_undefined.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        greaterThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_undefined.IsMatch(entity).Should().BeFalse();
        equal_success.IsMatch(entity).Should().BeTrue();
        equal_fail.IsMatch(entity).Should().BeFalse();
        equal_undefined.IsMatch(entity).Should().BeFalse();
    }

    [TestMethod]
    public void Query_Matcher_Operators_For_Booleans_Should_Be_Correct()
    {
        var entity = InMemoryTableEntity.CreateNew(new TableEntity("pk", "rk") { ["customProperty"] = true }, TimeProvider.System);

        static TextQueryFilterMatcher matcher(string query) => new(query, NullLoggerFactory.Instance);
        var equal_success = matcher("customProperty eq true");
        var equal_fail = matcher("customProperty eq false");
        var equal_undefined = matcher("customProperty eq '42'");

        equal_success.IsMatch(entity).Should().BeTrue();
        equal_fail.IsMatch(entity).Should().BeFalse();
        equal_undefined.IsMatch(entity).Should().BeFalse();
    }

    [TestMethod]
    public void Query_Matcher_Operators_For_Guids_Should_Be_Correct()
    {
        var guid = new Guid("7d8a1f3e-4b2c-4d5e-8f6a-9b0c1d2e3f4a");
        var entity = InMemoryTableEntity.CreateNew(new TableEntity("pk", "rk") { ["customProperty"] = guid }, TimeProvider.System);

        static TextQueryFilterMatcher matcher(string query) => new(query, NullLoggerFactory.Instance);

        var equal_success = matcher("customProperty eq guid'7d8a1f3e-4b2c-4d5e-8f6a-9b0c1d2e3f4a'");
        var equal_fail = matcher("customProperty eq guid'00000000-0000-0000-0000-000000000000'");
        var equal_undefined = matcher("customProperty eq '7d8a1f3e-4b2c-4d5e-8f6a-9b0c1d2e3f4a'");

        equal_success.IsMatch(entity).Should().BeTrue();
        equal_fail.IsMatch(entity).Should().BeFalse();
        equal_undefined.IsMatch(entity).Should().BeFalse();
    }

    [TestMethod]
    public void Query_Matcher_Operators_For_DateTimeOffsets_Should_Be_Correct()
    {
        var value = new DateTimeOffset(2024, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var entity = InMemoryTableEntity.CreateNew(new TableEntity("pk", "rk") { ["customProperty"] = value }, TimeProvider.System);

        static TextQueryFilterMatcher matcher(string query) => new(query, NullLoggerFactory.Instance);

        var lessThan_success = matcher("customProperty lt datetime'2024-06-16T00:00:00Z'");
        var lessThan_fail = matcher("customProperty lt datetime'2024-06-15T12:00:00Z'");
        var lessThan_undefined = matcher("customProperty lt '2024-06-16T00:00:00Z'");
        var lessThanOrEqual_success = matcher("customProperty le datetime'2024-06-15T12:00:00Z'");
        var lessThanOrEqual_fail = matcher("customProperty le datetime'2024-06-15T11:00:00Z'");
        var lessThanOrEqual_undefined = matcher("customProperty le '2024-06-15T12:00:00Z'");
        var greaterThan_success = matcher("customProperty gt datetime'2024-06-15T11:00:00Z'");
        var greaterThan_fail = matcher("customProperty gt datetime'2024-06-15T12:00:00Z'");
        var greaterThan_undefined = matcher("customProperty gt '2024-06-15T11:00:00Z'");
        var greaterThanOrEqual_success = matcher("customProperty ge datetime'2024-06-15T12:00:00Z'");
        var greaterThanOrEqual_fail = matcher("customProperty ge datetime'2024-06-16T00:00:00Z'");
        var greaterThanOrEqual_undefined = matcher("customProperty ge '2024-06-15T12:00:00Z'");
        var equal_success = matcher("customProperty eq datetime'2024-06-15T12:00:00Z'");
        var equal_fail = matcher("customProperty eq datetime'2024-06-16T00:00:00Z'");
        var equal_undefined = matcher("customProperty eq '2024-06-15T12:00:00Z'");

        lessThan_success.IsMatch(entity).Should().BeTrue();
        lessThan_fail.IsMatch(entity).Should().BeFalse();
        lessThan_undefined.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        lessThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_undefined.IsMatch(entity).Should().BeFalse();
        greaterThan_success.IsMatch(entity).Should().BeTrue();
        greaterThan_fail.IsMatch(entity).Should().BeFalse();
        greaterThan_undefined.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        greaterThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_undefined.IsMatch(entity).Should().BeFalse();
        equal_success.IsMatch(entity).Should().BeTrue();
        equal_fail.IsMatch(entity).Should().BeFalse();
        equal_undefined.IsMatch(entity).Should().BeFalse();
    }

    [TestMethod]
    public void Query_Matcher_Operators_For_Binary_Should_Be_Correct()
    {
        var value = new byte[] { 0x0A, 0x0B };
        var entity = InMemoryTableEntity.CreateNew(new TableEntity("pk", "rk") { ["customProperty"] = value, ["binaryDataProperty"] = new BinaryData(value) }, TimeProvider.System);

        static TextQueryFilterMatcher matcher(string query) => new(query, NullLoggerFactory.Instance);

        var lessThan_success = matcher("customProperty lt X'0B'");
        var lessThan_fail = matcher("customProperty lt X'0A0B'");
        var lessThanOrEqual_success = matcher("customProperty le X'0A0B'");
        var lessThanOrEqual_fail = matcher("customProperty le X'0A'");
        var greaterThan_success = matcher("customProperty gt X'0A'");
        var greaterThan_fail = matcher("customProperty gt X'0A0B'");
        var greaterThanOrEqual_success = matcher("customProperty ge X'0A0B'");
        var greaterThanOrEqual_fail = matcher("customProperty ge X'0B'");
        var equal_success = matcher("customProperty eq X'0A0B'");
        var equal_fail = matcher("customProperty eq X'0A'");
        var equal_undefined = matcher("customProperty eq '0A0B'");
        var equal_binaryData = matcher("binaryDataProperty eq X'0A0B'");
        var equal_malformed = () => matcher("customProperty eq binary'Cgs='");

        lessThan_success.IsMatch(entity).Should().BeTrue();
        lessThan_fail.IsMatch(entity).Should().BeFalse();
        lessThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        lessThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        greaterThan_success.IsMatch(entity).Should().BeTrue();
        greaterThan_fail.IsMatch(entity).Should().BeFalse();
        greaterThanOrEqual_success.IsMatch(entity).Should().BeTrue();
        greaterThanOrEqual_fail.IsMatch(entity).Should().BeFalse();
        equal_success.IsMatch(entity).Should().BeTrue();
        equal_fail.IsMatch(entity).Should().BeFalse();
        equal_undefined.IsMatch(entity).Should().BeFalse();
        equal_binaryData.IsMatch(entity).Should().BeTrue();
        equal_malformed.Should().Throw<Microsoft.OData.ODataException>();
    }
}

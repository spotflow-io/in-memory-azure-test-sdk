using Azure.Data.Tables;

using Spotflow.InMemory.Azure.Storage;

namespace Tests.Storage;

[TestClass]
public class StorageProviderTests

{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Blob_Clients_Should_Share_The_Selected_Account(bool useConnectionString)
    {
        var provider = new InMemoryStorageProvider();
        provider.AddAccount();
        var account = provider.AddAccount();

        var serviceContainer = provider.CreateBlobServiceClient(account.Name, useConnectionString).GetBlobContainerClient("container");
        var container = account.CreateBlobContainerClient("container", useConnectionString);
        var fromProvider = provider.CreateBlobContainerClient(account.Name, "container", useConnectionString);
        var fromAccount = account.CreateBlobServiceClient(useConnectionString).GetBlobContainerClient("container");

        container.Create();
        serviceContainer.UploadBlob("blob", BinaryData.FromString("content"));

        fromProvider.GetBlobClient("blob").DownloadContent().Value.Content.ToString().Should().Be("content");
        fromAccount.GetBlobClient("blob").DownloadContent().Value.Content.ToString().Should().Be("content");
        serviceContainer.CanGenerateSasUri.Should().Be(useConnectionString);
        container.CanGenerateSasUri.Should().Be(useConnectionString);
        fromProvider.CanGenerateSasUri.Should().Be(useConnectionString);
        fromAccount.CanGenerateSasUri.Should().Be(useConnectionString);
    }

    [TestMethod]
    public void Table_Clients_Should_Share_The_Selected_Account()
    {
        var provider = new InMemoryStorageProvider();
        provider.AddAccount();
        var account = provider.AddAccount();

        provider.CreateTableServiceClient(account.Name).CreateTable("items");
        account.CreateTableClient("items").AddEntity(new TableEntity("pk", "rk") { ["Value"] = 42 });

        var fromProvider = provider.CreateTableClient(account.Name, "items");
        var fromAccount = account.CreateTableServiceClient().GetTableClient("items");
        fromProvider.GetEntity<TableEntity>("pk", "rk").Value["Value"].Should().Be(42);
        fromAccount.GetEntity<TableEntity>("pk", "rk").Value["Value"].Should().Be(42);
    }

    [TestMethod]
    public void Service_Clients_Should_Select_The_Account_By_Name()
    {
        var provider = new InMemoryStorageProvider();
        var first = provider.AddAccount();
        var second = provider.AddAccount();

        provider.CreateBlobServiceClient(first.Name).Uri.Should().Be(first.BlobServiceUri);
        provider.CreateBlobServiceClient(second.Name).Uri.Should().Be(second.BlobServiceUri);
        provider.CreateTableServiceClient(first.Name).Uri.Should().Be(first.TableServiceUri);
        provider.CreateTableServiceClient(second.Name).Uri.Should().Be(second.TableServiceUri);

        Action createBlobClient = () => provider.CreateBlobServiceClient("non-existent");
        Action createTableClient = () => provider.CreateTableServiceClient("non-existent");

        createBlobClient.Should().Throw<InvalidOperationException>().WithMessage("Storage account 'non-existent' not found.");
        createTableClient.Should().Throw<InvalidOperationException>().WithMessage("Storage account 'non-existent' not found.");
    }

    [TestMethod]
    public void Get_Non_Existent_Account_Should_Throw()
    {
        var provider = new InMemoryStorageProvider();

        Action act = () => provider.GetAccount("non-existent");

        act
            .Should()
            .Throw<InvalidOperationException>()
            .WithMessage("Storage account 'non-existent' not found.");
    }
}

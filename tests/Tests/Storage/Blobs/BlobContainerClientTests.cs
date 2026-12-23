using System.Text;

using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;

using Spotflow.InMemory.Azure.Storage;
using Spotflow.InMemory.Azure.Storage.Blobs;
using Spotflow.InMemory.Azure.Storage.Resources;

using Tests.Utils;

namespace Tests.Storage.Blobs;

[TestClass]
public class BlobContainerClientTests
{
    [TestMethod]
    public void Constructor_With_Connection_String_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var connectionString = account.GetConnectionString();

        var client = new InMemoryBlobContainerClient(connectionString, "test", provider);

        AssertClientProperties(client, "test", account, canGenerateSasUri: true);
    }

    [TestMethod]
    public void Constructor_With_Uri_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var client = new InMemoryBlobContainerClient(account.GetBlobContainerSasUri("test"), provider);

        AssertClientProperties(client, "test", account);
    }

    [TestMethod]
    public void Constructor_With_Uri_Without_Container_Should_Fail()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount();

        var act = () => new InMemoryBlobContainerClient(account.BlobServiceUri, provider);

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("Blob container name must be specified when creating a blob container client.");
    }

    [TestMethod]
    public void Construct_From_Account_Should_Succeed()
    {
        var account = new InMemoryStorageProvider().AddAccount();

        var client = InMemoryBlobContainerClient.FromAccount(account, "test");

        AssertClientProperties(client, "test", account);
    }

    [TestMethod]
    public void Construct_From_Account_With_Connection_String_Should_Succeed()
    {
        var account = new InMemoryStorageProvider().AddAccount();

        var client = InMemoryBlobContainerClient.FromAccount(account, "test", useConnectionString: true);

        AssertClientProperties(client, "test", account, canGenerateSasUri: true);
    }

    private static void AssertClientProperties(InMemoryBlobContainerClient client, string expectedContainerName, InMemoryStorageAccount account, bool canGenerateSasUri = false)
    {
        var expectedUri = new Uri(account.BlobServiceUri, expectedContainerName);

        client.Uri.Should().Be(expectedUri);
        client.AccountName.Should().Be(account.Name);
        client.Name.Should().Be(expectedContainerName);
        client.CanGenerateSasUri.Should().Be(canGenerateSasUri);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Create_From_Service_Client_With_Invalid_Name_Should_Fail()
    {
        var serviceClient = ImplementationProvider.GetBlobServiceClient();

        var containerName = "abc--def";

        var containerClient = serviceClient.GetBlobContainerClient(containerName);

        var act = () => containerClient.Create();

        act.Should()
            .Throw<RequestFailedException>()
            .Where(e => e.ErrorCode == "InvalidResourceName");

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void GetProperties_For_Existing_Container_Should_Succeed()
    {
        var serviceClient = ImplementationProvider.GetBlobServiceClient();

        var containerName = "test-container-properties";

        var containerClient = serviceClient.GetBlobContainerClient(containerName);

        containerClient.CreateIfNotExists(metadata: new Dictionary<string, string> { { "Property1", "Value1" } });

        var properties = containerClient.GetProperties();

        properties.Should().NotBeNull();
        properties.Value.ETag.Should().NotBeNull();
        properties.Value.Metadata.Should().HaveCount(1);
        properties.Value.Metadata.Should().ContainKey("Property1").WhoseValue.Should().Be("Value1");

        var explicitlyQuotedEtag = new ETag(properties.Value.ETag.ToString("H"));

        explicitlyQuotedEtag.Should().Be(properties.Value.ETag);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobClient_Should_Return_Working_Client()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var blobName = Guid.NewGuid().ToString();

        var blobClient = containerClient.GetBlobClient(blobName);

        await blobClient.UploadAsync(BinaryData.FromString("test-data"));

        blobClient.DownloadContent().Value.Content.ToString().Should().Be("test-data");

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Exists_For_Non_Existing_Container_Should_Be_False()
    {
        var serviceClient = ImplementationProvider.GetBlobServiceClient();

        var containerName = Guid.NewGuid().ToString();

        var containerClient = serviceClient.GetBlobContainerClient(containerName);

        containerClient.Exists().Value.Should().BeFalse();
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Exists_For_Existing_Container_Should_Be_True()
    {
        var serviceClient = ImplementationProvider.GetBlobServiceClient();

        var containerName = nameof(Exists_For_Existing_Container_Should_Be_True)
            .ToLowerInvariant()
            .Replace("_", "-");

        var containerClient = serviceClient.GetBlobContainerClient(containerName);

        containerClient.CreateIfNotExists();

        containerClient.Exists().Value.Should().BeTrue();
    }

    [TestMethod]
    public void Delete_For_Existing_Container_Should_Succeed()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();
        containerClient.Create();
        containerClient.UploadBlob("blob", BinaryData.FromString("content"));

        containerClient.Delete().Status.Should().Be(202);

        containerClient.Exists().Value.Should().BeFalse();
    }

    [TestMethod]
    public void Delete_For_Missing_Container_Should_Fail()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        var delete = () => containerClient.Delete();

        delete.Should().Throw<RequestFailedException>()
            .Where(e => e.Status == 404 && e.ErrorCode == "ContainerNotFound");
    }

    [TestMethod]
    public async Task DeleteIfExists_Should_Report_Whether_Container_Was_Deleted()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();
        containerClient.Create();

        var deleted = await containerClient.DeleteIfExistsAsync();
        var missing = await containerClient.DeleteIfExistsAsync();

        deleted.Value.Should().BeTrue();
        deleted.GetRawResponse().Status.Should().Be(202);
        missing.Value.Should().BeFalse();
        missing.GetRawResponse().Status.Should().Be(404);
    }

    [TestMethod]
    public void Delete_Should_Respect_ETag_Conditions()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();
        containerClient.Create();
        var eTag = containerClient.GetProperties().Value.ETag;

        var deleteWithWrongETag = () => containerClient.Delete(
            new BlobRequestConditions { IfMatch = new ETag($"\"{Guid.NewGuid()}\"") });

        deleteWithWrongETag.Should().Throw<RequestFailedException>()
            .Where(e => e.Status == 412 && e.ErrorCode == "ConditionNotMet");

        containerClient.Delete(new BlobRequestConditions { IfMatch = eTag });
        containerClient.Exists().Value.Should().BeFalse();
    }


    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    [DataRow(10, 1, BlobStates.None, 10)]
    [DataRow(10, 1, BlobStates.Uncommitted, 11)]
    public void GetBlobs_Should_Return_Existing_Relevant_Blobs(int commitedCount, int uncommitedCount, BlobStates states, int expectedTotalCount)
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var blobNamePrefix = Guid.NewGuid().ToString();

        for (var i = 0; i < commitedCount; i++)
        {
            var blobClient = containerClient.GetBlobClient($"{blobNamePrefix}_test-blob-commited-{i:D10}");
            blobClient.Upload(BinaryData.FromString("test"));
        }

        for (var i = 0; i < uncommitedCount; i++)
        {
            var blockBlobClient = containerClient.GetBlockBlobClient($"{blobNamePrefix}_test-blob-uncommited-{i:D10}");
            blockBlobClient.StageBlock(Convert.ToBase64String([1]), BinaryData.FromString("test").ToStream());
        }

        containerClient.GetBlobs(traits: BlobTraits.None, prefix: blobNamePrefix, states: states, cancellationToken: default)
            .Should()
            .HaveCount(expectedTotalCount);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobs_Should_Return_Blobs_In_Lexicographic_Order()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var blobNamePrefix = Guid.NewGuid().ToString();

        int[] ordinals = [15, 8, 5, 4, 9, 12, 16, 7, 2, 13, 1, 6, 10, 3, 11, 14];

        var blobNames = ordinals
            .Select(i => $"{blobNamePrefix}_{i:D10}")
            .ToList();

        var payload = BinaryData.FromString("test");

        await Task.WhenAll(blobNames.Select(b => containerClient.UploadBlobAsync(b, payload)));

        var blobNamesSorted = ordinals
            .OrderBy(i => i)
            .Select(i => $"{blobNamePrefix}_{i:D10}")
            .ToList();

        containerClient.GetBlobs(states: BlobStates.None, traits: BlobTraits.None, prefix: blobNamePrefix, cancellationToken: default).Select(b => b.Name).Should().Equal(blobNamesSorted);
    }


    [TestMethod]
    [DataRow(10_000, 2000, true)]
    [DataRow(10_000, 2000, false)]
    [DataRow(10_000, 128, true)]
    [DataRow(10_000, 128, false)]
    [DataRow(49_851, 128, true)]
    [DataRow(49_851, 128, false)]
    [DataRow(123, 2000, true)]
    [DataRow(123, 2000, false)]
    public async Task GetBlobs_Should_Return_Existing_Blobs_In_Pages(int numberOfBlobs, int pageSizeHint, bool async)
    {
        var account = new InMemoryStorageProvider().AddAccount();

        var containerClient = InMemoryBlobContainerClient.FromAccount(account, "test");
        containerClient.Create();

        for (var i = 0; i < numberOfBlobs; i++)
        {
            var blobClient = containerClient.GetBlobClient($"blob-{i:D10}");
            blobClient.Upload(BinaryData.FromString("test"));
        }

        containerClient.GetBlobs(states: BlobStates.None, traits: BlobTraits.None).Should().HaveCount(numberOfBlobs);

        var expectedNumberOfPages = (int) Math.Ceiling((double) numberOfBlobs / pageSizeHint);

        var actualPageCount = await getPageCountAsync(containerClient, pageSizeHint, async);

        actualPageCount.Should().Be(expectedNumberOfPages);

        var firstPage = await getPageAsync(containerClient, 0, null, pageSizeHint, async);

        if (pageSizeHint >= numberOfBlobs)
        {
            firstPage.ContinuationToken.Should().BeNull();
            firstPage.Values.Should().HaveCount(numberOfBlobs);
            return;
        }

        firstPage.ContinuationToken.Should().NotBeNullOrEmpty();
        firstPage.Values.Should().HaveCount(pageSizeHint);
        firstPage.Values[0].Name.Should().Be("blob-0000000000");
        firstPage.Values[pageSizeHint - 1].Name.Should().Be($"blob-{pageSizeHint - 1:D10}");

        var secondPage = await getPageAsync(containerClient, 0, firstPage.ContinuationToken, pageSizeHint, async);

        secondPage.ContinuationToken.Should().NotBeNullOrEmpty();
        secondPage.Values.Should().HaveCount(pageSizeHint);
        secondPage.Values[0].Name.Should().Be($"blob-{pageSizeHint:D10}");
        secondPage.Values[pageSizeHint - 1].Name.Should().Be($"blob-{(pageSizeHint * 2) - 1:D10}");

        var lastPage = await getPageAsync(containerClient, expectedNumberOfPages - 1 - 2, secondPage.ContinuationToken, pageSizeHint, async);

        lastPage.ContinuationToken.Should().BeNull();
        lastPage.Values.Should().HaveCount(numberOfBlobs % pageSizeHint == 0 ? pageSizeHint : numberOfBlobs % pageSizeHint);


        static async ValueTask<int> getPageCountAsync(BlobContainerClient client, int pageSizeHint, bool async)
        {
            if (async)
            {
                var count = 0;

                await foreach (var page in client.GetBlobsAsync().AsPages(null, pageSizeHint))
                {
                    count++;
                }

                return count;
            }
            else
            {
                return client.GetBlobs().AsPages(null, pageSizeHint).Count();
            }
        }

        static async ValueTask<Page<BlobItem>> getPageAsync(BlobContainerClient client, int pageIndex, string? continuationToken, int pageSizeHint, bool async)
        {
            if (async)
            {
                var currentPageIndex = 0;

                await foreach (var page in client.GetBlobsAsync().AsPages(continuationToken, pageSizeHint))
                {
                    if (currentPageIndex == pageIndex)
                    {
                        return page;
                    }

                    currentPageIndex++;
                }

                throw new InvalidOperationException($"No page at index {pageIndex} not found.");
            }
            else
            {
                return client.GetBlobs().AsPages(continuationToken, pageSizeHint).ElementAt(pageIndex);
            }
        }
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void GetBlobs_Should_Resume_From_Next_Name_After_Deletes()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var blobNamePrefix = Guid.NewGuid().ToString();

        foreach (var suffix in new[] { "a", "b", "c", "d" })
        {
            containerClient.UploadBlob($"{blobNamePrefix}_{suffix}", BinaryData.FromString("test"));
        }

        var firstPage = containerClient.GetBlobs(states: BlobStates.None, traits: BlobTraits.None, prefix: blobNamePrefix, cancellationToken: default).AsPages(pageSizeHint: 1).First();

        containerClient.DeleteBlob($"{blobNamePrefix}_a");
        containerClient.DeleteBlob($"{blobNamePrefix}_b");

        var remainingBlobs = containerClient.GetBlobs(states: BlobStates.None, traits: BlobTraits.None, prefix: blobNamePrefix, cancellationToken: default).AsPages(firstPage.ContinuationToken).SelectMany(p => p.Values);

        remainingBlobs.Select(b => b.Name).Should().Equal($"{blobNamePrefix}_c", $"{blobNamePrefix}_d");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void GetBlobs_With_Invalid_Continuation_Token_Should_Fail()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var act = () => containerClient.GetBlobs(states: BlobStates.None, traits: BlobTraits.None, prefix: null, cancellationToken: default).AsPages("page-1").ToList();

        act.Should().Throw<RequestFailedException>().Where(e => e.Status == 400);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void GetBlobs_With_Metadata_Traits_Should_Return_Blobs_With_Metadata()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var blobNamePrefix = Guid.NewGuid().ToString();

        var blobClient = containerClient.GetBlobClient(blobNamePrefix);
        blobClient.Upload(BinaryData.FromString("test"), new BlobUploadOptions()
        {
            Metadata = new Dictionary<string, string>()
            {
                ["myProperty"] = "test"
            }
        });

        var blobs = containerClient.GetBlobs(states: BlobStates.None, prefix: blobNamePrefix, traits: BlobTraits.Metadata, cancellationToken: default).ToList();

        blobs.Should().HaveCount(1);
        var blob = blobs[0];

        blob.Name.Should().Be(blobNamePrefix);
        blob.Properties.ETag.Should().NotBeNull();
        blob.Properties.CreatedOn.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromHours(1));
        blob.Properties.LastModified.Should().Be(blob.Properties.CreatedOn);
        blob.Properties.ContentLength.Should().Be(4);
        blob.Properties.ContentType.Should().Be("application/octet-stream");
        blob.Properties.ContentEncoding.Should().Be("");
        blob.Metadata.Should().Contain(new Dictionary<string, string>()
        {
            ["myProperty"] = "test"
        });

    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void GetBlobs_With_Metadata_Traits_And_Uncommitted_States_Should_Return_Blobs_With_Empty_Metadata()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var blobNamePrefix = Guid.NewGuid().ToString();

        var blobClient = containerClient.GetBlockBlobClient(blobNamePrefix);
        var blockId = Convert.ToBase64String(Encoding.UTF8.GetBytes("test-block-id"));
        blobClient.StageBlock(blockId, BinaryData.FromString("test").ToStream());

        var blobs = containerClient.GetBlobs(prefix: blobNamePrefix, traits: BlobTraits.Metadata, states: BlobStates.Uncommitted, cancellationToken: default).ToList();

        blobs.Should().HaveCount(1);
        var blob = blobs[0];

        blob.Name.Should().Be(blobNamePrefix);
        blob.Properties.ETag.Should().Be(default(ETag));
        blob.Properties.CreatedOn.Should().Be(null);
        blob.Properties.LastModified.Should().Be(default(DateTimeOffset));
        blob.Properties.ContentLength.Should().Be(0);
        blob.Properties.ContentType.Should().BeNull();
        blob.Properties.ContentEncoding.Should().BeNull();
        blob.Metadata.Should().NotBeNull().And.BeEmpty();
    }

    [TestMethod]
    [DataRow(BlobTraits.CopyStatus, null)]
    [DataRow(BlobTraits.ImmutabilityPolicy, null)]
    [DataRow(BlobTraits.LegalHold, null)]
    [DataRow(BlobTraits.Tags, null)]
    [DataRow(BlobTraits.All, null)]
    [DataRow(null, BlobStates.Deleted)]
    [DataRow(null, BlobStates.DeletedWithVersions)]
    [DataRow(null, BlobStates.Snapshots)]
    [DataRow(null, BlobStates.Version)]
    [DataRow(null, BlobStates.All)]
    public void GetBlobs_With_Unsupported_Flag_Should_Result_In_Not_Supported_Exception(BlobTraits traits, BlobStates states)
    {
        var account = new InMemoryStorageProvider().AddAccount();

        var containerClient = InMemoryBlobContainerClient.FromAccount(account, "test");
        containerClient.Create();

        var act = () => containerClient.GetBlobs(prefix: "", traits: traits, states: states).ToList();

        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Upload_Blob_Should_Succeed()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var blobName = Guid.NewGuid().ToString();

        containerClient.UploadBlob(blobName, BinaryData.FromString("test"));

        containerClient.GetBlobClient(blobName).DownloadContent().Value.Content.ToString().Should().Be("test");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void Delete_Blob_Should_Succeed()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var blobName = Guid.NewGuid().ToString();

        containerClient.UploadBlob(blobName, BinaryData.FromString("test"));

        containerClient.GetBlobs(states: BlobStates.None, traits: BlobTraits.None, prefix: blobName, cancellationToken: default).Should().HaveCount(1);

        containerClient.DeleteBlob(blobName);

        containerClient.GetBlobs(states: BlobStates.None, traits: BlobTraits.None, prefix: blobName, cancellationToken: default).Should().BeEmpty();
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void GetBlobsByHierarchy_For_Empty_Container_Should_Succeed()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient(containerName: "empty");

        containerClient.CreateIfNotExists();

        containerClient.GetBlobsByHierarchy().Should().BeEmpty();
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobsByHierarchy_Without_Delimiter_Should_Succeed()
    {
        var blobs = new[] { "A/B/C", "A/B/D", "A/C", "B/C" };

        var expectedItems = new[]
        {
            (false, "A/B/C"),
            (false, "A/B/D"),
            (false, "A/C"),
            (false, "B/C")
        };

        await ShouldHaveBlobsHierarchyAsync(blobs, expectedItems, delimiter: null, prefix: null);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobsByHierarchy_Without_Prefix_Should_Return_Only_Top_Level_Directories_And_Blobs()
    {
        var blobs = new[] { "A", "A/B/C", "A/B/D", "A/C", "file.pdf", "B/C" };

        var expectedItems = new[]
        {
            (true, "A/"),
            (true, "B/"),
            (false, "A"),
            (false, "file.pdf")
        };

        await ShouldHaveBlobsHierarchyAsync(blobs, expectedItems, delimiter: "/", prefix: null);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobsByHierarchy_With_Directory_Prefix_Without_Delimiter_Should_Succeeed()
    {
        var blobs = new[] { "A", "A/B/C", "A/B/D", "A/C", "file.pdf", "B/C" };

        var expectedItems = new[]
        {
            (true, "A/"),
            (false, "A")
        };

        await ShouldHaveBlobsHierarchyAsync(blobs, expectedItems, delimiter: "/", prefix: "A");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobsByHierarchy_With_Directory_Prefix_Should_Succeed()
    {
        var blobs = new[] { "A", "A/B/C", "A/B/D", "A/C", "file.pdf", "B/C" };

        var expectedItems = new[]
        {
            (true, "A/B/"),
            (false, "A/C")
        };

        await ShouldHaveBlobsHierarchyAsync(blobs, expectedItems, delimiter: "/", prefix: "A/");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobsByHierarchy_Targeting_Specific_Blob_Should_Succeed()
    {
        var blobs = new[] { "A", "A/B/C", "A/B/D", "A/C", "file.pdf", "B/C" };

        var expectedItems = new[]
        {
            (false, "file.pdf")
        };

        await ShouldHaveBlobsHierarchyAsync(blobs, expectedItems, delimiter: "/", prefix: "file.pdf");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobsByHierarchy_With_Blobs_Starting_With_Slash_Should_Succeed()
    {
        var blobs = new[] { "A", "A//B/C", "A/B/D" };

        var expectedItems = new[]
        {
            (true, "A//"),
            (true, "A/B/"),
        };

        await ShouldHaveBlobsHierarchyAsync(blobs, expectedItems, delimiter: "/", prefix: "A/");
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public async Task GetBlobsByHierarchy_With_Blobs_Starting_With_Slash_Without_Prefix_Should_Succeed()
    {
        var blobs = new[] { "/A" };

        var expectedItems = new[]
        {
            (true, "/"),
        };

        await ShouldHaveBlobsHierarchyAsync(blobs, expectedItems, delimiter: "/", prefix: null);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void GetBlobsByHierarchy_Should_Page_In_Name_Order_With_Directories_First_In_Each_Page()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        containerClient.CreateIfNotExists();

        var testPrefix = Guid.NewGuid().ToString() + "/";

        foreach (var name in new[] { "A", "B/1", "C", "D/1", "D/2" })
        {
            containerClient.UploadBlob($"{testPrefix}{name}", BinaryData.FromString("test"));
        }

        var firstPage = containerClient.GetBlobsByHierarchy(traits: BlobTraits.None, states: BlobStates.None, prefix: testPrefix, delimiter: "/").AsPages(pageSizeHint: 2).First();

        containerClient.DeleteBlob($"{testPrefix}B/1");

        var secondPage = containerClient.GetBlobsByHierarchy(traits: BlobTraits.None, states: BlobStates.None, prefix: testPrefix, delimiter: "/").AsPages(firstPage.ContinuationToken, pageSizeHint: 2).First();

        ShouldHaveBlobsHierarchy(firstPage.Values, [(true, "B/"), (false, "A")], testPrefix);
        ShouldHaveBlobsHierarchy(secondPage.Values, [(true, "D/"), (false, "C")], testPrefix);
    }

    [TestMethod]
    public void GenerateSasUri_Should_Succeed()
    {
        var provider = new InMemoryStorageProvider();

        var account = provider.AddAccount("testaccount");

        var connectionString = account.GetConnectionString();

        var client = new InMemoryBlobContainerClient(connectionString, "test-container", provider);

        var sasUri = client.GenerateSasUri(BlobContainerSasPermissions.Read, new DateTimeOffset(2025, 01, 03, 17, 46, 00, TimeSpan.Zero));

        var expectedUri = $"https://testaccount.blob.storage.in-memory.example.com/test-container?sv=2026-02-06&se=2025-01-03T17%3A46%3A00Z&sr=c&sp=r&sig=*";

        sasUri.ToString().Should().Match(expectedUri);
    }

    [TestMethod]
    [TestCategory(TestCategory.AzureInfra)]
    public void GenerateSasUri_Without_Key_Should_Throw()
    {
        var containerClient = ImplementationProvider.GetBlobContainerClient();

        var act = () => containerClient.GenerateSasUri(BlobContainerSasPermissions.Read, new DateTimeOffset(2025, 01, 03, 17, 46, 00, TimeSpan.Zero));

        act.Should().Throw<ArgumentNullException>().WithMessage("Value cannot be null. (Parameter 'sharedKeyCredential')");
    }

    private static async Task ShouldHaveBlobsHierarchyAsync(IReadOnlyList<string> blobs, IReadOnlyList<(bool IsPrefix, string Value)> expectedItems, string? delimiter, string? prefix)
    {
        var client = ImplementationProvider.GetBlobContainerClient();

        var testPrefix = Guid.NewGuid().ToString() + "/";

        client.CreateIfNotExists();

        var data = BinaryData.FromString("test");

        var uploadTasks = blobs.Select(name => client.UploadBlobAsync($"{testPrefix}{name}", data));

        await Task.WhenAll(uploadTasks);

        var queryPrefix = $"{testPrefix}{prefix}";

        var actualItems = client.GetBlobsByHierarchy(traits: BlobTraits.None, states: BlobStates.None, prefix: queryPrefix, delimiter: delimiter).ToList();

        ShouldHaveBlobsHierarchy(actualItems, expectedItems, testPrefix);
    }

    private static void ShouldHaveBlobsHierarchy(IReadOnlyList<BlobHierarchyItem> actual, IReadOnlyList<(bool IsDirectoryPrefix, string Value)> expected, string prefix)
    {
        var actualItems = actual.Select(i => new
        {
            DirectoryPrefix = (string?) i.Prefix,
            BlobName = i.Blob?.Name
        });

        var expectedItems = expected.Select(i =>
        {
            var value = $"{prefix}{i.Value}";

            return new
            {
                DirectoryPrefix = i.IsDirectoryPrefix ? value : null,
                BlobName = i.IsDirectoryPrefix ? null : value
            };
        });

        actualItems.Should().Equal(expectedItems);

    }



}

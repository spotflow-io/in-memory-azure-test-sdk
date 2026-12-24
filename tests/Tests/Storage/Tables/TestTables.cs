using Azure;
using Azure.Data.Tables;

namespace Tests.Storage.Tables;

// Real Azure accounts are shared between runs, so each test uses a unique name prefix and deletes its tables.
internal sealed class TestTables : IDisposable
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
            DeleteTables(createFailure);
            throw;
        }
    }

    public string Prefix { get; }

    public string Name(string suffix) => Prefix + suffix;

    public void Dispose() => DeleteTables();

    // If any delete fails, the thrown exception also includes earlierFailures, so the original error isn't lost.
    private void DeleteTables(params Exception[] earlierFailures)
    {
        var deleteFailures = new List<Exception>();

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
                deleteFailures.Add(ex);
            }
        }

        _names.Clear();

        if (deleteFailures.Count > 0)
        {
            throw new AggregateException([.. earlierFailures, .. deleteFailures]);
        }
    }
}

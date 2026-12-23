using Azure;

namespace Spotflow.InMemory.Azure.Internals;

/// <summary>Paging rules of one kind of listing.</summary>
internal abstract class InMemoryPaging<T>
{
    /// <summary>Gets the key that identifies where the item is in the listing. Items must be sorted by it.</summary>
    public abstract InMemoryPageKey GetKey(T item, int position);

    /// <summary>Handles a continuation token that was not issued by the listing.</summary>
    public virtual InMemoryPageKey ParseUnrecognizedToken(string token)
    {
        throw new RequestFailedException(400, "Continuation token is not valid.");
    }

    /// <summary>Changes the order of items within a single page.</summary>
    public virtual IEnumerable<T> ArrangePage(IEnumerable<T> items) => items;
}

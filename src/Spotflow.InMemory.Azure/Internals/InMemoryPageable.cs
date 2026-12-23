using Azure;

namespace Spotflow.InMemory.Azure.Internals;

internal static class InMemoryPageable
{
    internal class YieldingAsync<T>(IReadOnlyList<T> items, int maxPageSize, InMemoryPaging<T> paging) : AsyncPageable<T> where T : notnull
    {
        private readonly int _maxPageSize = maxPageSize <= 0 ? throw new ArgumentOutOfRangeException(nameof(maxPageSize)) : maxPageSize;

        public override async IAsyncEnumerable<Page<T>> AsPages(string? continuationToken = null, int? pageSizeHint = null)
        {
            if (pageSizeHint <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSizeHint));
            }

            await Task.Yield();

            var pages = PreparePages(items, _maxPageSize, pageSizeHint, continuationToken, paging);

            foreach (var page in pages)
            {
                await Task.Yield();
                yield return page;
            }
        }
    }

    public class Sync<T>(IReadOnlyList<T> items, int maxPageSize, InMemoryPaging<T> paging) : Pageable<T> where T : notnull
    {
        private readonly int _maxPageSize = maxPageSize <= 0 ? throw new ArgumentOutOfRangeException(nameof(maxPageSize)) : maxPageSize;

        public override IEnumerable<Page<T>> AsPages(string? continuationToken = null, int? pageSizeHint = null)
        {
            if (pageSizeHint <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSizeHint));
            }

            var pages = PreparePages(items, _maxPageSize, pageSizeHint, continuationToken, paging);

            foreach (var page in pages)
            {
                yield return page;
            }
        }
    }


    private static IEnumerable<Page<T>> PreparePages<T>(
        IReadOnlyList<T> items,
        int maxPageSize,
        int? pageSizeHint,
        string? startToken,
        InMemoryPaging<T> paging)
    {
        if (pageSizeHint <= 0)
        {
            throw new InvalidOperationException(nameof(pageSizeHint));
        }

        var pageSize = Math.Min(pageSizeHint ?? maxPageSize, maxPageSize);

        var startIndex = FindStartIndex(items, startToken, paging);

        var numberOfPages = Math.Max(1, (int) Math.Ceiling((double) (items.Count - startIndex) / pageSize));

        for (var pageIndex = 0; pageIndex < numberOfPages; pageIndex++)
        {
            var isLastPage = pageIndex == numberOfPages - 1;

            var pageStartIndex = startIndex + (pageIndex * pageSize);

            var nextPageStartIndex = pageStartIndex + pageSize;

            var continuationToken = isLastPage ? null : paging.GetKey(items[nextPageStartIndex], nextPageStartIndex).ToToken();

            var itemsInPage = paging.ArrangePage(items.Skip(pageStartIndex).Take(pageSize)).ToList();

            var page = Page<T>.FromValues(itemsInPage, continuationToken, new InMemoryResponse(200));

            yield return page;
        }

    }

    /// <summary>Finds the first item at or after the key in the token, so it works even if that exact item was deleted.</summary>
    private static int FindStartIndex<T>(IReadOnlyList<T> items, string? token, InMemoryPaging<T> paging)
    {
        if (string.IsNullOrEmpty(token))
        {
            return 0;
        }

        var startKey = InMemoryPageKey.TryFromToken(token) ?? paging.ParseUnrecognizedToken(token);

        for (var i = 0; i < items.Count; i++)
        {
            if (!paging.GetKey(items[i], i).IsBefore(startKey))
            {
                return i;
            }
        }

        return items.Count;
    }
}

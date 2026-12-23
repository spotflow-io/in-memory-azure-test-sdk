using System.Text.Json;

namespace Spotflow.InMemory.Azure.Internals;

/// <summary>Sort key of a listed item. The key of the next item is used as the continuation token.</summary>
internal sealed class InMemoryPageKey(params string[] parts)
{
    private readonly string[] _parts = parts;

    /// <summary>Compares parts one by one in ordinal order. Parts missing in either key are ignored.</summary>
    public bool IsBefore(InMemoryPageKey other)
    {
        return _parts.Zip(other._parts, string.CompareOrdinal).FirstOrDefault(result => result != 0) < 0;
    }

    public string ToToken() => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(_parts));

    public static InMemoryPageKey? TryFromToken(string token)
    {
        try
        {
            var parts = JsonSerializer.Deserialize<string[]>(Convert.FromBase64String(token));
            return parts is null ? null : new(parts);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}

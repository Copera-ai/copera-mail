namespace GNative.Desktop.Reader;

/// <summary>First and last of an indexable list without enumerating it.</summary>
internal static class ListExtensions
{
    public static T? FirstOrNone<T>(this IReadOnlyList<T> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.Count > 0 ? list[0] : default;
    }

    public static T? LastOrNone<T>(this IReadOnlyList<T> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.Count > 0 ? list[^1] : default;
    }
}

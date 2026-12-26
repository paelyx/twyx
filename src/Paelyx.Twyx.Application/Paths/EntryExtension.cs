namespace Paelyx.Twyx.Application.Paths;

public static class EntryExtension
{
    public static int GetStemLength(string? name, bool isDirectory)
    {
        if (string.IsNullOrEmpty(name) || isDirectory)
            return name?.Length ?? 0;

        var lastDot = name.LastIndexOf('.');
        return lastDot > 0 && lastDot < name.Length - 1 ? lastDot : name.Length;
    }

    public static ReadOnlySpan<char> GetSpan(string? name, bool isDirectory)
    {
        if (string.IsNullOrEmpty(name) || isDirectory)
            return ReadOnlySpan<char>.Empty;

        var stemLength = GetStemLength(name, isDirectory: false);
        return stemLength < name.Length ? name.AsSpan(stemLength + 1) : ReadOnlySpan<char>.Empty;
    }

    public static string Get(string? name, bool isDirectory)
    {
        var span = GetSpan(name, isDirectory);
        return span.IsEmpty ? "" : span.ToString();
    }
}

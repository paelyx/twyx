namespace Paelyx.Twyx.Application.Favorites;

public static class FavoriteNameValidator
{
    private static readonly char[] LineBreakChars = ['\r', '\n', '\u0085', '\u2028', '\u2029'];

    public static FavoriteError? Validate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return FavoriteError.EmptyName;

        if (name.AsSpan().ContainsAny(LineBreakChars))
            return FavoriteError.MultilineName;

        return null;
    }

    public static string SanitizeDefaultName(string candidate, string fallbackPath)
    {
        var singleLine = ReplaceLineBreaks(candidate);
        if (Validate(singleLine) is null)
            return singleLine;

        var fallback = ReplaceLineBreaks(fallbackPath);
        return Validate(fallback) is null ? fallback : "Folder";
    }

    private static string ReplaceLineBreaks(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.AsSpan().ContainsAny(LineBreakChars))
            return value;

        var buffer = value.ToCharArray();
        for (var i = 0; i < buffer.Length; i++)
        {
            if (Array.IndexOf(LineBreakChars, buffer[i]) >= 0)
                buffer[i] = ' ';
        }

        return new string(buffer);
    }
}

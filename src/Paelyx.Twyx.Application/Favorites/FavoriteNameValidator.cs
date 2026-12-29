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
}

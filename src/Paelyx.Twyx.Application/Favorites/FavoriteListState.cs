namespace Paelyx.Twyx.Application.Favorites;

public static class FavoriteListState
{
    public static int FindIndexByPath(IReadOnlyList<Favorite> favorites, string path)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        var key = FavoriteTargetResolver.GetComparisonKey(path);
        for (var i = 0; i < favorites.Count; i++)
        {
            if (string.Equals(FavoriteTargetResolver.GetComparisonKey(favorites[i].Path), key, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    public static FavoriteMutationOutcome Add(IReadOnlyList<Favorite> current, string path)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (!FavoriteTargetResolver.TryCanonicalizePath(path, out var canonical))
            return new(Changed: false, current, Error: FavoriteError.InvalidPath);

        var existingIndex = FindIndexByPath(current, canonical);
        if (existingIndex >= 0)
            return new(Changed: false, current, Error: FavoriteError.AlreadyExists);

        var defaultName = FavoriteTargetResolver.GetDefaultName(canonical);
        if (FavoriteNameValidator.Validate(defaultName) is { } nameError)
            return new(Changed: false, current, Error: nameError);

        var updated = new Favorite[current.Count + 1];
        for (var i = 0; i < current.Count; i++)
            updated[i] = current[i];
        updated[^1] = new Favorite(defaultName, canonical);

        return new(Changed: true, updated);
    }

    public static FavoriteMutationOutcome Rename(IReadOnlyList<Favorite> current, string path, string newName)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (FavoriteNameValidator.Validate(newName) is { } validationError)
            return new(Changed: false, current, Error: validationError);

        var index = FindIndexByPath(current, path);
        if (index < 0)
            return new(Changed: false, current, Error: FavoriteError.NotFound);

        var existing = current[index];
        if (string.Equals(existing.Name, newName, StringComparison.Ordinal))
            return new(Changed: false, current);

        var updated = new Favorite[current.Count];
        for (var i = 0; i < current.Count; i++)
            updated[i] = current[i];
        updated[index] = existing with { Name = newName };

        return new(Changed: true, updated);
    }

    public static FavoriteMutationOutcome Remove(IReadOnlyList<Favorite> current, string path)
    {
        ArgumentNullException.ThrowIfNull(current);

        var index = FindIndexByPath(current, path);
        if (index < 0)
            return new(Changed: false, current, Error: FavoriteError.NotFound);

        var updated = new Favorite[current.Count - 1];
        for (var i = 0; i < index; i++)
            updated[i] = current[i];
        for (var i = index + 1; i < current.Count; i++)
            updated[i - 1] = current[i];

        return new(Changed: true, updated);
    }
}

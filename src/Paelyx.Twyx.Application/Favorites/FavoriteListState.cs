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
            return new(FavoriteMutationKind.Add, Changed: false, current, Error: FavoriteError.InvalidPath);

        var existingIndex = FindIndexByPath(current, canonical);
        if (existingIndex >= 0)
            return new(FavoriteMutationKind.Add, Changed: false, current, Entry: current[existingIndex], Error: FavoriteError.AlreadyExists);

        var defaultName = FavoriteTargetResolver.GetDefaultName(canonical);
        if (FavoriteNameValidator.Validate(defaultName) is { } nameError)
            return new(FavoriteMutationKind.Add, Changed: false, current, Error: nameError);

        var entry = new Favorite(defaultName, canonical);
        var updated = new Favorite[current.Count + 1];
        for (var i = 0; i < current.Count; i++)
            updated[i] = current[i];
        updated[^1] = entry;

        return new(FavoriteMutationKind.Add, Changed: true, updated, Entry: entry);
    }

    public static FavoriteMutationOutcome Rename(IReadOnlyList<Favorite> current, string path, string newName)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (FavoriteNameValidator.Validate(newName) is { } validationError)
            return new(FavoriteMutationKind.Rename, Changed: false, current, Error: validationError);

        var index = FindIndexByPath(current, path);
        if (index < 0)
            return new(FavoriteMutationKind.Rename, Changed: false, current, Error: FavoriteError.NotFound);

        var existing = current[index];
        if (string.Equals(existing.Name, newName, StringComparison.Ordinal))
            return new(FavoriteMutationKind.Rename, Changed: false, current, Entry: existing);

        var updated = new Favorite[current.Count];
        for (var i = 0; i < current.Count; i++)
            updated[i] = current[i];
        var renamed = existing with { Name = newName };
        updated[index] = renamed;

        return new(FavoriteMutationKind.Rename, Changed: true, updated, Entry: renamed);
    }

    public static FavoriteMutationOutcome Remove(IReadOnlyList<Favorite> current, string path)
    {
        ArgumentNullException.ThrowIfNull(current);

        var index = FindIndexByPath(current, path);
        if (index < 0)
            return new(FavoriteMutationKind.Remove, Changed: false, current, Error: FavoriteError.NotFound);

        var removed = current[index];
        var updated = new Favorite[current.Count - 1];
        for (var i = 0; i < index; i++)
            updated[i] = current[i];
        for (var i = index + 1; i < current.Count; i++)
            updated[i - 1] = current[i];

        return new(FavoriteMutationKind.Remove, Changed: true, updated, Entry: removed);
    }
}

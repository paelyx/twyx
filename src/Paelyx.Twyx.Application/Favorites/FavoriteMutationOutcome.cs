namespace Paelyx.Twyx.Application.Favorites;

public sealed record FavoriteMutationOutcome(
    FavoriteMutationKind Kind,
    bool Changed,
    IReadOnlyList<Favorite> Favorites,
    Favorite? Entry = null,
    FavoriteError? Error = null,
    string? Detail = null);

namespace Paelyx.Twyx.Application.Favorites;

public sealed record FavoriteMutationOutcome(
    bool Changed,
    IReadOnlyList<Favorite> Favorites,
    FavoriteError? Error = null,
    string? Detail = null);

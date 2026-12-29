namespace Paelyx.Twyx.Application.Favorites;

public sealed record FavoriteStoreLoadResult(
    IReadOnlyList<Favorite>? Favorites,
    FavoriteError? Error,
    string? Detail = null,
    string? Version = null);

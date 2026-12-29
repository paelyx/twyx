using Paelyx.Twyx.Application.Favorites;

namespace Paelyx.Twyx.Host.Settings;

internal sealed class UnavailableFavoritesStore(string error) : IFavoritesStore
{
    public FavoriteStoreLoadResult Load(CancellationToken cancellationToken = default) => new(null, FavoriteError.PathResolutionFailed, error);
    public FavoriteStoreSaveResult Save(IReadOnlyList<Favorite> favorites, string? expectedVersion) =>
        new(FavoriteError.PathResolutionFailed, error);
}

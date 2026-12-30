namespace Paelyx.Twyx.Application.Favorites;

public interface IFavoritesStore
{
    FavoriteStoreLoadResult Load(CancellationToken cancellationToken = default);
    FavoriteStoreSaveResult Save(IReadOnlyList<Favorite> favorites, string? expectedVersion);
}

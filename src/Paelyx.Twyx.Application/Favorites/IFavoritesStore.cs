namespace Paelyx.Twyx.Application.Favorites;

public interface IFavoritesStore
{
    FavoriteStoreLoadResult Load();
    FavoriteStoreSaveResult Save(IReadOnlyList<Favorite> favorites, string? expectedVersion);
}

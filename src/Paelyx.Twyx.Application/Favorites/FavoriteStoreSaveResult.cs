namespace Paelyx.Twyx.Application.Favorites;

public sealed record FavoriteStoreSaveResult(
    FavoriteError? Error = null,
    string? Detail = null)
{
    public static FavoriteStoreSaveResult Success { get; } = new();
    public bool Succeeded => Error is null;
}

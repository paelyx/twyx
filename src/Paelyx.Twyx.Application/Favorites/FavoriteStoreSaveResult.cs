namespace Paelyx.Twyx.Application.Favorites;

public sealed record FavoriteStoreSaveResult(
    FavoriteError? Error = null,
    string? Detail = null,
    string? Version = null)
{
    public static FavoriteStoreSaveResult Success { get; } = new();
    public bool Succeeded => Error is null;
}

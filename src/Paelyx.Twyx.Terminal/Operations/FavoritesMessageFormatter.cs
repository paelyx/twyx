using Paelyx.Twyx.Application.Favorites;
using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Operations;

internal static class FavoritesMessageFormatter
{
    public static string FormatAddOutcome(FavoriteMutationOutcome outcome) => outcome.Error switch
    {
        null => "Added to favorites",
        FavoriteError.AlreadyExists => "Already in favorites",
        FavoriteError.InvalidPath => "Cannot add this path to favorites.",
        FavoriteError.CorruptData => "Favorites file is corrupted.",
        FavoriteError.UnsupportedSchemaVersion => "Unsupported favorites file version.",
        FavoriteError.AccessDenied => "Access denied to favorites file.",
        FavoriteError.Conflict => "Favorites changed in another session. Retry or open favorites to reload.",
        FavoriteError.PathResolutionFailed => FormatDetailOrFallback(outcome.Detail, "Could not resolve favorites file path."),
        _ => "Could not save favorites."
    };

    public static string FormatError(FavoriteError error, string? detail = null) => error switch
    {
        FavoriteError.InvalidPath => "Invalid folder path.",
        FavoriteError.EmptyName => "Name cannot be empty or whitespace.",
        FavoriteError.MultilineName => "Name must be a single line.",
        FavoriteError.NotFound => "Favorite entry no longer exists.",
        FavoriteError.AlreadyExists => "Already in favorites.",
        FavoriteError.CorruptData => FormatDetailOrFallback(detail, "Favorites file is corrupted. Fix or move it, then retry."),
        FavoriteError.UnsupportedSchemaVersion => FormatDetailOrFallback(detail, "Unsupported favorites file version."),
        FavoriteError.AccessDenied => FormatDetailOrFallback(detail, "Access denied to favorites file."),
        FavoriteError.Conflict => FormatDetailOrFallback(detail, "Favorites file was modified by another session. Reload and try again."),
        FavoriteError.PathResolutionFailed => FormatDetailOrFallback(detail, "Could not resolve favorites file path."),
        _ => FormatDetailOrFallback(detail, "Could not read or save favorites file.")
    };

    public static string FormatNavigationError(PathNavigationError error) => error switch
    {
        PathNavigationError.InvalidPath => "Invalid folder path.",
        PathNavigationError.NotFound => "Folder not found.",
        PathNavigationError.NotADirectory => "Path is not a directory.",
        PathNavigationError.AccessDenied => "Access denied.",
        PathNavigationError.PaneChanged => "Pane changed. Reopen favorites.",
        _ => "Could not read directory."
    };

    private static string FormatDetailOrFallback(string? detail, string fallback) =>
        string.IsNullOrWhiteSpace(detail) ? fallback : detail;
}

namespace Paelyx.Twyx.Application.Favorites;

public enum FavoriteError
{
    InvalidPath,
    EmptyName,
    MultilineName,
    NotFound,
    AlreadyExists,
    CorruptData,
    UnsupportedSchemaVersion,
    AccessDenied,
    IoError,
    PathResolutionFailed,
    Conflict
}

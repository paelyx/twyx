namespace Paelyx.Twyx.FileSystem;

internal readonly record struct PathInspection(
    bool Exists,
    bool IsDirectory,
    bool IsReadOnly,
    bool IsUnsupportedReparsePoint,
    uint ReparseTag,
    int Win32Error);

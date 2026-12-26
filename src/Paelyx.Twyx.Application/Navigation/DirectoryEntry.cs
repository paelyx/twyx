namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct DirectoryEntry(
    string Name,
    bool IsDirectory,
    DateTimeOffset CreatedUtc = default,
    long? SizeBytes = null,
    bool IsHidden = false);

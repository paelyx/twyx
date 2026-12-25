namespace Paelyx.Twyx.FileSystem;

internal sealed record StreamEnumerationResult(
    StreamEnumerationStatus Status,
    IReadOnlyDictionary<string, long> AlternateStreams,
    int Win32Error = 0);

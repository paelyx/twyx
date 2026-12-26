namespace Paelyx.Twyx.FileSystem.Inspection;

internal sealed record StreamEnumerationResult(
    StreamEnumerationStatus Status,
    IReadOnlyDictionary<string, long> AlternateStreams,
    int Win32Error = 0);

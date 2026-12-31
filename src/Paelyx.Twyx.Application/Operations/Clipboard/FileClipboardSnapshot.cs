using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed record FileClipboardSnapshot(IReadOnlyList<string> Paths, FileOperationKind Kind, uint Version)
{
    public bool Matches(FileClipboardSnapshot other) =>
        Version == other.Version && Kind == other.Kind && Paths.SequenceEqual(other.Paths, StringComparer.Ordinal);

    public static bool IsValidPath(string path)
    {
        if (path.Length > 32767 || Utf16Text.IndexOfUnpairedSurrogate(path) >= 0 ||
            PathComparison.ResolveAbsolutePath(path) != path || string.IsNullOrEmpty(PathComparison.GetEntryName(path)))
            return false;

        var root = Path.GetPathRoot(path)!;
        return path[root.Length..].TrimStart('\\').Split('\\').All(segment =>
            EntryNameValidator.ValidateSingleName(segment) is null);
    }
}

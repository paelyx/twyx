using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed record FileClipboardSnapshot
{
    public FileClipboardSnapshot(IEnumerable<string> paths, FileOperationKind kind, uint version)
    {
        Kind = kind;
        Version = version;
        Paths = [];
        if (kind is not (FileOperationKind.Copy or FileOperationKind.Move))
            return;

        // Stop the decoder on the first invalid path and discard any valid prefix.
        var valid = true;
        var unique = paths.TakeWhile(path => valid = IsValidPath(path)).Distinct(StringComparer.Ordinal).ToArray();
        if (valid && unique.Length > 0)
        {
            Paths = Array.AsReadOnly(unique);
            IsValid = true;
        }
    }

    public IReadOnlyList<string> Paths { get; }
    public FileOperationKind Kind { get; }
    public uint Version { get; init; }
    public bool IsValid { get; }

    public bool Matches(FileClipboardSnapshot other) =>
        Version == other.Version && Kind == other.Kind && Paths.SequenceEqual(other.Paths, StringComparer.Ordinal);

    private static bool IsValidPath(string path)
    {
        if (path.Length > 32767 || Utf16Text.IndexOfUnpairedSurrogate(path) >= 0)
            return false;

        // Validate drive paths directly. UNC paths also need the server and share checks.
        ReadOnlySpan<char> names;
        if (path is [var drive, ':', '\\', ..] && char.IsAsciiLetter(drive))
            names = path.AsSpan(3);
        else if (path.StartsWith(@"\\", StringComparison.Ordinal) && PathComparison.ResolveAbsolutePath(path) == path)
            names = path.AsSpan(Path.GetPathRoot(path)!.Length).TrimStart('\\');
        else
            return false;

        foreach (var range in names.Split('\\'))
            if (EntryNameValidator.ValidateSegment(names[range]) is not null)
                return false;
        return !names.IsEmpty;
    }
}

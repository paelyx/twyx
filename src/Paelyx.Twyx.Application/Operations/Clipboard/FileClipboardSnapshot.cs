using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed record FileClipboardSnapshot
{
    public FileClipboardSnapshot(IReadOnlyList<string> paths, FileOperationKind kind, uint version)
    {
        Kind = kind;
        Version = version;
        Paths = Array.AsReadOnly(paths.Distinct(StringComparer.Ordinal).ToArray());
        IsValid = kind is FileOperationKind.Copy or FileOperationKind.Move && Paths.Count > 0 && Paths.All(IsValidPath);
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

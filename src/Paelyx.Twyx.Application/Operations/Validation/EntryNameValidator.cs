using System.Collections.Frozen;

namespace Paelyx.Twyx.Application.Operations.Validation;

public static class EntryNameValidator
{
    private static readonly FrozenSet<string> ReservedDeviceNames =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static NameValidationError? ValidateSingleName(string? name) => ValidateSegment(name.AsSpan());

    internal static NameValidationError? ValidateSegment(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty)
            return NameValidationError.Empty;

        if (name is "." or "..")
            return NameValidationError.DotName;

        foreach (var ch in name)
        {
            if (ch is '\\' or '/')
                return NameValidationError.ContainsSeparator;

            if (ch <= '\u001F' || ch is '<' or '>' or ':' or '"' or '|' or '?' or '*')
                return NameValidationError.InvalidCharacters;
        }

        if (name[^1] is '.' or ' ')
            return NameValidationError.TrailingDotOrSpace;

        // Windows rejects device names even with extensions (e.g. CON.txt, NUL.md, COM1.log)
        // and even with spaces before the first dot (e.g. "CON .txt").
        var dotIndex = name.IndexOf('.');
        var basePart = (dotIndex >= 0 ? name[..dotIndex] : name).TrimEnd(' ');
        if (ReservedDeviceNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(basePart))
            return NameValidationError.ReservedDeviceName;

        return null;
    }
}

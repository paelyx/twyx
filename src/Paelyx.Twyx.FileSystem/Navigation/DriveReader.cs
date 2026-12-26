using System.Collections.Immutable;
using System.Security;
using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.FileSystem.Navigation;

public static class DriveReader
{
    public static DriveListing Read(CancellationToken token) =>
        Read(Directory.GetLogicalDrives, token);

    internal static DriveListing Read(Func<string[]> getLogicalDrives, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var roots = getLogicalDrives();
            var builder = ImmutableArray.CreateBuilder<DriveEntry>(roots.Length);
            foreach (var root in roots)
            {
                token.ThrowIfCancellationRequested();
                if (TryParseDrive(root, out var entry))
                    builder.Add(entry);
            }

            if (builder.Count == 0)
                return DriveListing.Empty;

            builder.Sort(static (a, b) => a.Letter.CompareTo(b.Letter));
            return new DriveListing(builder.DrainToImmutable());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            return DriveListing.Failure;
        }
    }

    private static bool TryParseDrive(string root, out DriveEntry entry)
    {
        if (root.Length >= 2 && root[1] == ':' && char.IsAsciiLetter(root[0]))
        {
            var letter = char.ToUpperInvariant(root[0]);
            entry = new DriveEntry(letter, $"{letter}:\\");
            return true;
        }

        entry = default;
        return false;
    }
}

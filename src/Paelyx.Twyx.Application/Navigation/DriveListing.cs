using System.Collections.Immutable;

namespace Paelyx.Twyx.Application.Navigation;

public sealed record DriveListing
{
    public ImmutableArray<DriveEntry> Drives { get; }
    public bool Failed { get; }

    public DriveListing(ImmutableArray<DriveEntry> drives)
    {
        Drives = drives.IsDefault ? [] : drives;
    }

    private DriveListing(bool failed)
    {
        Drives = [];
        Failed = failed;
    }

    public bool Contains(char letter)
    {
        var upper = char.ToUpperInvariant(letter);
        foreach (var drive in Drives)
        {
            if (drive.Letter == upper)
                return true;
        }

        return false;
    }

    public bool TryGetDrive(char letter, out DriveEntry entry)
    {
        var upper = char.ToUpperInvariant(letter);
        foreach (var drive in Drives)
        {
            if (drive.Letter == upper)
            {
                entry = drive;
                return true;
            }
        }

        entry = default;
        return false;
    }

    public int IndexOf(char letter)
    {
        var upper = char.ToUpperInvariant(letter);
        for (var i = 0; i < Drives.Length; i++)
        {
            if (Drives[i].Letter == upper)
                return i;
        }

        return -1;
    }

    public bool SequenceEqual(DriveListing? other)
    {
        if (other is null || Failed != other.Failed || Drives.Length != other.Drives.Length)
            return false;

        for (var i = 0; i < Drives.Length; i++)
        {
            if (Drives[i] != other.Drives[i])
                return false;
        }

        return true;
    }

    public static DriveListing Empty { get; } = new([]);
    public static DriveListing Failure { get; } = new(failed: true);
}

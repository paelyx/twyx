using Paelyx.Twyx.Application.Navigation.Tree;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneProjection
{
    private DirectoryTree? _tree;

    public int Count => _tree?.Count ?? 0;

    public void BindTree(DirectoryTree tree) => _tree = tree;

    public PaneEntry EntryAt(int index) =>
        _tree?.EntryAt(index) ?? throw new ArgumentOutOfRangeException(nameof(index));

    public bool IsEligible(int index) => (uint)index < (uint)Count;

    public int? FindNextEligible(int fromIndex, int step)
    {
        if (step == 0)
            return null;

        var count = Count;
        for (var next = fromIndex + step; (uint)next < (uint)count; next += step)
        {
            if (IsEligible(next))
                return next;
        }

        return null;
    }

    public static int? FindNextEligible(int count, int fromIndex, int step, Func<int, bool> isEligible)
    {
        if (step == 0 || count <= 0)
            return null;

        for (var next = fromIndex + step; (uint)next < (uint)count; next += step)
        {
            if (isEligible(next))
                return next;
        }

        return null;
    }

    public IEnumerable<(string FullPath, bool IsDirectory)> EligibleEntries() =>
        EligibleEntries(Count, IsEligible, EntryAt);

    public static IEnumerable<(string FullPath, bool IsDirectory)> EligibleEntries(
        int count, Func<int, bool> isEligible, Func<int, PaneEntry> entryAt)
    {
        for (var i = 0; i < count; i++)
        {
            if (!isEligible(i))
                continue;

            var entry = entryAt(i);
            yield return (entry.FullPath, entry.Entry.IsDirectory);
        }
    }
}

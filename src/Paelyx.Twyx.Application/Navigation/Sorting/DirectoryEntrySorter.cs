using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal static class DirectoryEntrySorter
{
    public static DirectoryListing Sort(
        DirectoryListing listing,
        PaneSort sort,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (listing.Error is not null || listing.Entries.Length <= 1)
            return listing;

        var comparer = DirectoryEntryComparer.For(sort);
        if (IsSorted(listing.Entries, comparer))
            return listing;

        token.ThrowIfCancellationRequested();
        var sorted = new DirectoryEntry[listing.Entries.Length];
        listing.Entries.CopyTo(sorted);
        Array.Sort(sorted, comparer);
        token.ThrowIfCancellationRequested();

        return new DirectoryListing(ImmutableCollectionsMarshal.AsImmutableArray(sorted));
    }

    public static List<NodeSortResult> SortTree(
        IReadOnlyList<NodeSortInput> inputs,
        PaneSort sort,
        CancellationToken token = default)
    {
        var comparer = DirectoryEntryComparer.For(sort);
        var results = new List<NodeSortResult>(inputs.Count);

        foreach (var input in inputs)
        {
            token.ThrowIfCancellationRequested();
            var entries = input.Listing.Entries;
            if (entries.Length <= 1 || IsSorted(entries, comparer))
                continue;

            var sorted = new DirectoryEntry[entries.Length];
            entries.CopyTo(sorted);
            Array.Sort(sorted, comparer);
            token.ThrowIfCancellationRequested();

            var newChildIndices = RemapChildIndices(entries, sorted, input.ChildIndices, comparer);
            var newListing = new DirectoryListing(ImmutableCollectionsMarshal.AsImmutableArray(sorted));
            results.Add(new NodeSortResult(input.Node, newListing, newChildIndices));
        }

        return results;
    }

    private static bool IsSorted(ImmutableArray<DirectoryEntry> entries, DirectoryEntryComparer comparer)
    {
        for (var i = 1; i < entries.Length; i++)
        {
            if (comparer.Compare(entries[i - 1], entries[i]) > 0)
                return false;
        }

        return true;
    }

    private static int[] RemapChildIndices(
        ImmutableArray<DirectoryEntry> original,
        DirectoryEntry[] sorted,
        int[] childIndices,
        DirectoryEntryComparer comparer)
    {
        if (childIndices.Length == 0)
            return [];

        var mapped = new int[childIndices.Length];
        HashSet<int>? claimed = null;

        for (var i = 0; i < childIndices.Length; i++)
        {
            var target = original[childIndices[i]];
            var pos = Array.BinarySearch(sorted, target, comparer);
            if (pos < 0)
                throw new InvalidOperationException("Sorted entries no longer contain an existing branch entry.");

            // Walk to the start of any equal-key run (defensive against duplicate synthetic entries).
            while (pos > 0 && comparer.Compare(sorted[pos - 1], target) == 0)
                pos--;

            if (pos + 1 < sorted.Length && comparer.Compare(sorted[pos + 1], target) == 0)
            {
                claimed ??= [];
                while (!claimed.Add(pos))
                    pos++;
            }

            mapped[i] = pos;
        }

        return mapped;
    }
}

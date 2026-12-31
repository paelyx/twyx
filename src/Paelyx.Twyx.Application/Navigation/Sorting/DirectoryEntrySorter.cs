using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal static class DirectoryEntrySorter
{
    private const int CancelCheckMask = 0x3FF;
    private const int CancellableSortThreshold = 1024;

    public static DirectoryListing SortAndResolve(
        DirectoryListing listing,
        PaneSort sort,
        RootSelectionTarget? target,
        out int? selectedIndex,
        CancellationToken token = default)
    {
        var sorted = Sort(listing, sort, token);
        selectedIndex = null;
        if (sorted.Error is null && target is { } selection && !selection.TryResolve(sorted, out selectedIndex))
            return DirectoryListing.Failure(DirectoryReadError.ReadFailed);

        return sorted;
    }

    public static DirectoryListing Sort(
        DirectoryListing listing,
        PaneSort sort,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (listing.Error is not null || listing.Entries.Length <= 1)
            return listing;

        var comparer = DirectoryEntryComparer.For(sort);
        if (IsSorted(listing.Entries, comparer, token))
            return listing;

        token.ThrowIfCancellationRequested();
        var sorted = new DirectoryEntry[listing.Entries.Length];
        listing.Entries.CopyTo(sorted);
        SortArray(sorted, comparer, token);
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
            if (entries.Length <= 1 || IsSorted(entries, comparer, token))
                continue;

            var sorted = new DirectoryEntry[entries.Length];
            entries.CopyTo(sorted);
            SortArray(sorted, comparer, token);
            token.ThrowIfCancellationRequested();

            var newChildIndices = RemapChildIndices(entries, sorted, input.ChildIndices, comparer);
            var newListing = new DirectoryListing(ImmutableCollectionsMarshal.AsImmutableArray(sorted));
            results.Add(new NodeSortResult(input.Node, newListing, newChildIndices));
        }

        return results;
    }

    private static bool IsSorted(
        ImmutableArray<DirectoryEntry> entries,
        DirectoryEntryComparer comparer,
        CancellationToken token)
    {
        for (var i = 1; i < entries.Length; i++)
        {
            if ((i & CancelCheckMask) == 0)
                token.ThrowIfCancellationRequested();

            if (comparer.Compare(entries[i - 1], entries[i]) > 0)
                return false;
        }

        return true;
    }

    internal static void SortArray(
        DirectoryEntry[] entries,
        DirectoryEntryComparer comparer,
        CancellationToken token)
    {
        if (!token.CanBeCanceled || entries.Length < CancellableSortThreshold)
        {
            Array.Sort(entries, comparer);
            return;
        }

        try
        {
            Array.Sort(entries, new CancellableComparer(comparer, token));
        }
        catch (InvalidOperationException ex) when (ex.InnerException is OperationCanceledException && token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
        }
    }

    private sealed class CancellableComparer(DirectoryEntryComparer inner, CancellationToken token)
        : IComparer<DirectoryEntry>
    {
        private int _comparisons;

        public int Compare(DirectoryEntry x, DirectoryEntry y)
        {
            if ((++_comparisons & CancelCheckMask) == 0)
                token.ThrowIfCancellationRequested();

            return inner.Compare(x, y);
        }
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

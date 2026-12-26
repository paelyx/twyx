using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal sealed class DirectoryEntryComparer : IComparer<DirectoryEntry>
{
    private static readonly DirectoryEntryComparer NameAsc = new(PaneSortColumn.Name, ascending: true);
    private static readonly DirectoryEntryComparer NameDesc = new(PaneSortColumn.Name, ascending: false);
    private static readonly DirectoryEntryComparer TypeAsc = new(PaneSortColumn.Type, ascending: true);
    private static readonly DirectoryEntryComparer TypeDesc = new(PaneSortColumn.Type, ascending: false);
    private static readonly DirectoryEntryComparer DateAsc = new(PaneSortColumn.Date, ascending: true);
    private static readonly DirectoryEntryComparer DateDesc = new(PaneSortColumn.Date, ascending: false);
    private static readonly DirectoryEntryComparer SizeAsc = new(PaneSortColumn.Size, ascending: true);
    private static readonly DirectoryEntryComparer SizeDesc = new(PaneSortColumn.Size, ascending: false);

    private readonly PaneSortColumn _column;
    private readonly bool _ascending;

    private DirectoryEntryComparer(PaneSortColumn column, bool ascending)
    {
        _column = column;
        _ascending = ascending;
    }

    public static DirectoryEntryComparer For(PaneSort sort) => (sort.Column, sort.Direction) switch
    {
        (PaneSortColumn.Name, SortDirection.Ascending) => NameAsc,
        (PaneSortColumn.Name, SortDirection.Descending) => NameDesc,
        (PaneSortColumn.Type, SortDirection.Ascending) => TypeAsc,
        (PaneSortColumn.Type, SortDirection.Descending) => TypeDesc,
        (PaneSortColumn.Date, SortDirection.Ascending) => DateAsc,
        (PaneSortColumn.Date, SortDirection.Descending) => DateDesc,
        (PaneSortColumn.Size, SortDirection.Ascending) => SizeAsc,
        (PaneSortColumn.Size, SortDirection.Descending) => SizeDesc,
        _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null)
    };

    public int Compare(DirectoryEntry x, DirectoryEntry y) => _column switch
    {
        PaneSortColumn.Name => CompareByName(x, y),
        PaneSortColumn.Type => CompareByType(x, y),
        PaneSortColumn.Date => CompareByDate(x, y),
        PaneSortColumn.Size => CompareBySize(x, y),
        _ => 0
    };

    private int CompareByName(DirectoryEntry x, DirectoryEntry y)
    {
        if (x.IsDirectory != y.IsDirectory)
            return x.IsDirectory ? -1 : 1;

        return _ascending ? CompareNames(x.Name, y.Name) : CompareNames(y.Name, x.Name);
    }

    private int CompareByType(DirectoryEntry x, DirectoryEntry y)
    {
        if (x.IsDirectory != y.IsDirectory)
            return x.IsDirectory ? 1 : -1;

        if (x.IsDirectory)
            return CompareNames(x.Name, y.Name);

        var extX = EntryExtension.GetSpan(x.Name, isDirectory: false);
        var extY = EntryExtension.GetSpan(y.Name, isDirectory: false);
        var cmp = _ascending
            ? extX.CompareTo(extY, StringComparison.OrdinalIgnoreCase)
            : extY.CompareTo(extX, StringComparison.OrdinalIgnoreCase);

        return cmp != 0 ? cmp : CompareNames(x.Name, y.Name);
    }

    private int CompareByDate(DirectoryEntry x, DirectoryEntry y)
    {
        var cmp = _ascending
            ? x.CreatedUtc.CompareTo(y.CreatedUtc)
            : y.CreatedUtc.CompareTo(x.CreatedUtc);

        return cmp != 0 ? cmp : CompareNames(x.Name, y.Name);
    }

    private int CompareBySize(DirectoryEntry x, DirectoryEntry y)
    {
        if (x.IsDirectory != y.IsDirectory)
            return x.IsDirectory ? 1 : -1;

        if (x.IsDirectory)
            return CompareNames(x.Name, y.Name);

        var sizeX = x.SizeBytes ?? 0;
        var sizeY = y.SizeBytes ?? 0;
        var cmp = _ascending ? sizeX.CompareTo(sizeY) : sizeY.CompareTo(sizeX);
        return cmp != 0 ? cmp : CompareNames(x.Name, y.Name);
    }

    private static int CompareNames(string a, string b)
    {
        var cmp = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        return cmp != 0 ? cmp : string.Compare(a, b, StringComparison.Ordinal);
    }
}

namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct PaneSort(PaneSortColumn Column, SortDirection Direction)
{
    public static PaneSort Default { get; } = new(PaneSortColumn.Name, SortDirection.Ascending);

    public static SortDirection InitialDirection(PaneSortColumn column) => column switch
    {
        PaneSortColumn.Name => SortDirection.Ascending,
        PaneSortColumn.Type => SortDirection.Ascending,
        PaneSortColumn.Date => SortDirection.Descending,
        PaneSortColumn.Size => SortDirection.Descending,
        _ => throw new ArgumentOutOfRangeException(nameof(column), column, null)
    };

    public PaneSort Next(PaneSortColumn column)
    {
        if (Column != column)
            return new(column, InitialDirection(column));

        return new(column, Direction == SortDirection.Ascending
            ? SortDirection.Descending
            : SortDirection.Ascending);
    }
}

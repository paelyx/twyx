namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct PaneRowParts(
    string Prefix,
    string Name,
    string Label,
    string Type,
    string Date,
    string Size,
    bool IsMarked = false)
{
    // Prefix contains only spaces and the single-column tree marker.
    public int NameCellWidth => Prefix.Length + TerminalText.MeasureColumns(Name) +
        (Label.Length == 0 ? 0 : TerminalText.MeasureColumns(Label));
}

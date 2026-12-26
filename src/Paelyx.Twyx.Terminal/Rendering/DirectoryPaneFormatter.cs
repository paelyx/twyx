using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class DirectoryPaneFormatter
{
    private const int IndentPerDepth = 2;
    private const string ExpandedMarker = "▾ ";
    private const string LabelSeparator = "  ";
    private const int MinWidthForInlineLabel = 6;

    public static string Title(DirectoryPane pane, int maxWidth)
    {
        if (pane.OpenError is { } openError)
            return TerminalText.Clip(ErrorMessage(openError), maxWidth);

        if (pane.RefreshError is { } refreshError)
            return TerminalText.Clip($"{ErrorMessage(refreshError)} (Ctrl+R retry)", maxWidth);

        return TerminalText.Clip(pane.LoadingPath ?? pane.Path, maxWidth, keepEnd: true);
    }

    public static string? Status(DirectoryPane pane) => pane switch
    {
        { LoadingPath: not null } => "Loading…",
        { ReadError: { } error } => ErrorMessage(error),
        { EntryCount: 0 } => "Directory is empty",
        _ => null
    };

    public static string Entry(DirectoryEntry entry, int width, bool selected) =>
        Entry(new PaneEntry("", entry), width, selected);

    public static string Entry(PaneEntry entry, int width, bool selected)
    {
        var contentWidth = width - 1;
        var suffix = entry.Entry.IsDirectory ? "\\" : "";

        if (entry.Depth == 0 && !entry.IsExpanded && entry.BranchError is null)
        {
            var name = TerminalText.Clip(entry.Entry.Name, contentWidth - suffix.Length) + suffix;
            if (!selected)
                return name;

            var padding = contentWidth - TerminalText.MeasureColumns(name);
            return " " + name + new string(' ', padding);
        }

        var indent = Math.Min(entry.Depth * IndentPerDepth, contentWidth / 2);
        var remaining = contentWidth - indent;
        var showMarker = entry.IsExpanded && remaining >= ExpandedMarker.Length + 1 + suffix.Length;
        var marker = showMarker ? ExpandedMarker : "";
        remaining -= marker.Length;

        var body = FormatBody(entry.Entry.Name, suffix, BranchLabel(entry), remaining);
        var text = indent > 0 || marker.Length > 0
            ? new string(' ', indent) + marker + body
            : body;

        if (!selected)
            return text;

        var fill = Math.Max(0, contentWidth - TerminalText.MeasureColumns(text));
        return " " + text + new string(' ', fill);
    }

    private static string FormatBody(string name, string suffix, string? label, int width)
    {
        if (label is null || width < MinWidthForInlineLabel)
            return TerminalText.Clip(name, width - suffix.Length) + suffix;

        var fullName = name + suffix;
        var fullNameColumns = TerminalText.MeasureColumns(fullName);
        var labelColumns = TerminalText.MeasureColumns(label);
        if (fullNameColumns + LabelSeparator.Length + labelColumns <= width)
            return fullName + LabelSeparator + label;

        var reservedForLabel = Math.Min(labelColumns, width / 2);
        var maxNameColumns = Math.Max(3, width - LabelSeparator.Length - reservedForLabel);
        var namePart = fullNameColumns <= maxNameColumns
            ? fullName
            : TerminalText.Clip(name, maxNameColumns - suffix.Length) + suffix;

        var labelBudget = width - TerminalText.MeasureColumns(namePart) - LabelSeparator.Length;
        var labelPart = TerminalText.Clip(label, labelBudget);
        return labelPart.Length > 0 ? namePart + LabelSeparator + labelPart : namePart;
    }

    private static string? BranchLabel(PaneEntry entry) => entry switch
    {
        { BranchState: BranchState.Loading } => "Loading…",
        { BranchState: BranchState.Empty } => "Directory is empty",
        { BranchError: { } error } => ErrorMessage(error),
        _ => null
    };

    private static string ErrorMessage(DirectoryReadError error) =>
        error == DirectoryReadError.AccessDenied ? "Access denied" : "Could not read directory";
}

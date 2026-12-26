using System.Globalization;
using System.Text;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class DirectoryPaneFormatter
{
    private const int IndentPerDepth = 2;
    private const string ExpandedMarker = "▾ ";
    private const string LabelSeparator = "  ";
    private const int MinWidthForInlineLabel = 6;
    private const int MinTitleWidth = 5;
    private const int TitlePaddingWidth = 4;
    private const int MinOffsetBeforeHeaders = 10;

    public static string Title(DirectoryPane pane, int maxWidth)
    {
        if (pane.OpenError is { } openError)
            return TerminalText.Clip(ErrorMessage(openError), maxWidth);

        if (pane.RefreshError is { } refreshError)
            return TerminalText.Clip($"{ErrorMessage(refreshError)} (Ctrl+R retry)", maxWidth);

        return TerminalText.Clip(pane.LoadingPath ?? pane.Path, maxWidth, keepEnd: true);
    }

    public static PaneHeaderLayout Header(DirectoryPane pane, int width)
    {
        if (width < MinTitleWidth)
            return PaneHeaderLayout.Empty;

        var layout = PaneColumnLayout.Create(width);
        var sort = pane.Sort;
        var candidates = BuildHeaderSegments(layout, sort, width);

        var hasError = pane.OpenError is not null || pane.RefreshError is not null;
        if (hasError)
        {
            var rawError = pane.OpenError is { } openError
                ? ErrorMessage(openError)
                : $"{ErrorMessage(pane.RefreshError!.Value)} (Ctrl+R retry)";
            var minHeaderOffset = TerminalText.MeasureColumns(rawError) + TitlePaddingWidth;
            var fitting = candidates.Where(segment => segment.Offset >= minHeaderOffset).ToList();
            var maxTitleWidth = fitting.Count > 0 ? fitting[0].Offset - TitlePaddingWidth : width - TitlePaddingWidth;
            return new(TerminalText.Clip(rawError, maxTitleWidth), fitting);
        }

        var pathMaxWidth = candidates.Count > 0 ? candidates[0].Offset - TitlePaddingWidth : width - TitlePaddingWidth;
        var pathTitle = TerminalText.Clip(pane.LoadingPath ?? pane.Path, pathMaxWidth, keepEnd: true);
        return new(pathTitle, candidates);
    }

    public static string? Status(DirectoryPane pane) => pane switch
    {
        { LoadingPath: not null } => "Loading…",
        { ReadError: { } error } => ErrorMessage(error),
        { EntryCount: 0 } => "Directory is empty",
        _ => null
    };

    public static string FormatType(DirectoryEntry entry) =>
        EntryExtension.Get(entry.Name, entry.IsDirectory);

    public static string FormatDate(DateTimeOffset createdUtc, TimeZoneInfo? timeZone = null)
    {
        if (createdUtc == default)
            return "";

        var tz = timeZone ?? TimeZoneInfo.Local;
        var offset = tz.GetUtcOffset(createdUtc);
        var localTicks = createdUtc.UtcTicks + offset.Ticks;
        if (localTicks < DateTime.MinValue.Ticks || localTicks > DateTime.MaxValue.Ticks)
            return createdUtc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var local = new DateTime(localTicks, DateTimeKind.Local);
        return local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string FormatSize(long? sizeBytes)
    {
        if (sizeBytes is not long raw)
            return "";

        var bytes = Math.Max(0, raw);
        if (bytes == 0)
            return "0 B";
        if (bytes < 1_000)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        if (bytes < 1_000_000)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_000m:0.##} KB");
        if (bytes <= 1_000_000_000)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_000_000m:0.##} MB");

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_000_000_000m:0.##} GB");
    }

    public static string FormatSizeForWidth(long? sizeBytes, int maxColumns)
    {
        var formatted = FormatSize(sizeBytes);
        if (formatted.Length <= maxColumns || sizeBytes is not long raw || raw <= 1_000_000_000)
            return TerminalText.Clip(formatted, maxColumns);

        var gb = raw / 1_000_000_000m;
        var oneDecimal = string.Create(CultureInfo.InvariantCulture, $"{gb:0.#} GB");
        if (oneDecimal.Length <= maxColumns)
            return oneDecimal;

        var whole = string.Create(CultureInfo.InvariantCulture, $"{gb:0} GB");
        if (whole.Length <= maxColumns)
            return whole;

        var scientific = string.Create(CultureInfo.InvariantCulture, $"{gb:0.##e0} GB");
        if (scientific.Length <= maxColumns)
            return scientific;

        var compactScientific = string.Create(CultureInfo.InvariantCulture, $"{gb:0.#e0} GB");
        if (compactScientific.Length <= maxColumns)
            return compactScientific;

        var coarseScientific = string.Create(CultureInfo.InvariantCulture, $"{gb:0e0} GB");
        return coarseScientific.Length <= maxColumns ? coarseScientific : TerminalText.Clip(whole, maxColumns);
    }

    public static string Entry(DirectoryEntry entry, int width, bool selected, TimeZoneInfo? timeZone = null) =>
        Entry(new PaneEntry("", entry), width, selected, timeZone);

    public static string Entry(PaneEntry entry, int width, bool selected, TimeZoneInfo? timeZone = null)
    {
        var layout = PaneColumnLayout.Create(width);
        var parts = FormatRowParts(entry, layout, timeZone);
        return BuildRow(parts, layout, selected);
    }

    public static PaneRowParts FormatRowParts(PaneEntry entry, PaneColumnLayout layout, TimeZoneInfo? timeZone = null)
    {
        var cachedUtcMinute = long.MinValue;
        var cachedDate = "";
        return FormatRowParts(entry, layout, timeZone, ref cachedUtcMinute, ref cachedDate);
    }

    public static PaneRowParts FormatRowParts(
        PaneEntry entry,
        PaneColumnLayout layout,
        TimeZoneInfo? timeZone,
        ref long cachedUtcMinute,
        ref string cachedDate)
    {
        if (!layout.HasMetadataColumns)
        {
            var (narrowText, narrowStart, narrowLength) = FormatNameCell(entry, layout.NameWidth);
            return new(narrowText, "", "", "", narrowStart, narrowLength);
        }

        var typeText = layout.ShowType && !entry.Entry.IsDirectory
            ? TerminalText.Clip(FormatType(entry.Entry), layout.TypeWidth)
            : "";

        var dateText = "";
        if (layout.ShowDate)
        {
            var createdUtc = entry.Entry.CreatedUtc;
            if (createdUtc != default)
            {
                var utcMinute = createdUtc.UtcTicks / TimeSpan.TicksPerMinute;
                if (utcMinute == cachedUtcMinute && cachedDate.Length > 0)
                {
                    dateText = cachedDate;
                }
                else
                {
                    dateText = FormatDate(createdUtc, timeZone);
                    cachedUtcMinute = utcMinute;
                    cachedDate = dateText;
                }
            }
        }

        var sizeText = layout.ShowSize && !entry.Entry.IsDirectory
            ? FormatSizeForWidth(entry.Entry.SizeBytes, layout.SizeWidth)
            : "";

        var nameBudget = layout.NameWidth;
        if (entry.Entry.IsDirectory && BranchLabel(entry) is not null)
        {
            nameBudget = dateText.Length > 0
                ? Math.Max(layout.NameWidth, layout.DateX - 2 - layout.NameX)
                : Math.Max(layout.NameWidth, layout.Width - 1 - layout.NameX);
        }

        var (nameText, nameStart, nameLength) = FormatNameCell(entry, nameBudget);
        return new(nameText, typeText, dateText, sizeText, nameStart, nameLength);
    }

    public static string BuildRow(PaneRowParts parts, PaneColumnLayout layout, bool selected)
    {
        if (!layout.HasMetadataColumns)
        {
            if (!selected)
                return parts.Name;

            var fill = Math.Max(0, layout.NameWidth - TerminalText.MeasureColumns(parts.Name));
            return " " + parts.Name + new string(' ', fill);
        }

        var sb = new StringBuilder(layout.Width);
        if (selected)
            sb.Append(' ');

        sb.Append(parts.Name);
        var col = layout.NameX + TerminalText.MeasureColumns(parts.Name);

        if (parts.Type.Length > 0)
        {
            sb.Append(' ', Math.Max(0, layout.TypeX - col));
            sb.Append(parts.Type);
            col = layout.TypeX + TerminalText.MeasureColumns(parts.Type);
        }

        if (parts.Date.Length > 0)
        {
            sb.Append(' ', Math.Max(0, layout.DateX - col));
            sb.Append(parts.Date);
            col = layout.DateX + parts.Date.Length;
        }

        if (parts.Size.Length > 0)
        {
            var sizeCols = TerminalText.MeasureColumns(parts.Size);
            var targetX = layout.SizeX + layout.SizeWidth - sizeCols;
            sb.Append(' ', Math.Max(0, targetX - col));
            sb.Append(parts.Size);
            col = targetX + sizeCols;
        }

        if (selected && col < layout.Width)
            sb.Append(' ', layout.Width - col);

        return sb.ToString();
    }

    private static List<PaneHeaderSegment> BuildHeaderSegments(PaneColumnLayout layout, PaneSort sort, int width)
    {
        var segments = new List<PaneHeaderSegment>(4);
        int? leftmostOffset = null;

        if (layout.ShowSize)
        {
            var text = FormatColumnHeader(PaneSortColumn.Size, sort);
            var offset = width - 1 - text.Length;
            segments.Add(new(offset, text));
            leftmostOffset = offset;
        }

        if (layout.ShowDate)
        {
            var text = FormatColumnHeader(PaneSortColumn.Date, sort);
            var offset = layout.DateX - 1;
            segments.Add(new(offset, text));
            leftmostOffset = offset;
        }

        if (layout.ShowType)
        {
            var text = FormatColumnHeader(PaneSortColumn.Type, sort);
            var offset = layout.TypeX - 1;
            segments.Add(new(offset, text));
            leftmostOffset = offset;
        }

        var activeVisibleInRightColumns =
            (sort.Column == PaneSortColumn.Type && layout.ShowType) ||
            (sort.Column == PaneSortColumn.Date && layout.ShowDate) ||
            (sort.Column == PaneSortColumn.Size && layout.ShowSize);

        var leftSlotText = activeVisibleInRightColumns
            ? " Name "
            : FormatColumnHeader(sort.Column, sort);

        var anchor = leftmostOffset ?? (width - 1);
        var minSlotOffset = layout.HasMetadataColumns ? MinOffsetBeforeHeaders : MinOffsetBeforeHeaders - 1;
        var preferredOffset = anchor - 2 - leftSlotText.Length;
        var tightOffset = anchor - 1 - leftSlotText.Length;

        if (preferredOffset >= minSlotOffset)
            segments.Add(new(preferredOffset, leftSlotText));
        else if (tightOffset >= minSlotOffset)
            segments.Add(new(tightOffset, leftSlotText));

        segments.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
        return segments;
    }

    private static string FormatColumnHeader(PaneSortColumn column, PaneSort activeSort)
    {
        var label = column switch
        {
            PaneSortColumn.Name => "Name",
            PaneSortColumn.Type => "Type",
            PaneSortColumn.Date => "Date",
            PaneSortColumn.Size => "Size",
            _ => ""
        };

        if (activeSort.Column != column)
            return $" {label} ";

        var arrow = activeSort.Direction == SortDirection.Ascending ? '↑' : '↓';
        return $" {label} {arrow} ";
    }

    private static (string Text, int NameStart, int NameLength) FormatNameCell(PaneEntry entry, int contentWidth)
    {
        var suffix = entry.Entry.IsDirectory ? "\\" : "";

        if (entry.Depth == 0 && !entry.IsExpanded && entry.BranchError is null)
        {
            var text = TerminalText.Clip(entry.Entry.Name, contentWidth - suffix.Length) + suffix;
            return (text, 0, text.Length);
        }

        var indent = Math.Min(entry.Depth * IndentPerDepth, contentWidth / 2);
        var remaining = contentWidth - indent;
        var showMarker = entry.IsExpanded && remaining >= ExpandedMarker.Length + 1 + suffix.Length;
        var marker = showMarker ? ExpandedMarker : "";
        remaining -= marker.Length;

        var (body, nameLength) = FormatBody(entry.Entry.Name, suffix, BranchLabel(entry), remaining);
        if (indent == 0 && marker.Length == 0)
            return (body, 0, nameLength);

        var prefixLength = indent + marker.Length;
        return (new string(' ', indent) + marker + body, prefixLength, nameLength);
    }

    private static (string Text, int NameLength) FormatBody(string name, string suffix, string? label, int width)
    {
        if (label is null || width < MinWidthForInlineLabel)
        {
            var onlyName = TerminalText.Clip(name, width - suffix.Length) + suffix;
            return (onlyName, onlyName.Length);
        }

        var fullName = name + suffix;
        var fullNameColumns = TerminalText.MeasureColumns(fullName);
        var labelColumns = TerminalText.MeasureColumns(label);
        if (fullNameColumns + LabelSeparator.Length + labelColumns <= width)
            return (fullName + LabelSeparator + label, fullName.Length);

        var reservedForLabel = Math.Min(labelColumns, width / 2);
        var maxNameColumns = Math.Max(3, width - LabelSeparator.Length - reservedForLabel);
        var namePart = fullNameColumns <= maxNameColumns
            ? fullName
            : TerminalText.Clip(name, maxNameColumns - suffix.Length) + suffix;

        var labelBudget = width - TerminalText.MeasureColumns(namePart) - LabelSeparator.Length;
        var labelPart = TerminalText.Clip(label, labelBudget);
        return labelPart.Length > 0
            ? (namePart + LabelSeparator + labelPart, namePart.Length)
            : (namePart, namePart.Length);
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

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

    public static PaneHeaderLayout Header(DirectoryPane pane, int width, string? retryKeyText = null, bool filterInHeader = false)
    {
        if (width < MinTitleWidth)
            return PaneHeaderLayout.Empty;

        var layout = PaneColumnLayout.Create(width);
        var sort = pane.Sort;
        var candidates = BuildHeaderSegments(layout, sort, width);

        var hasError = pane.OpenError is not null || pane.RefreshError is not null;
        var isLoading = pane.LoadingPath is not null;
        if (hasError)
        {
            var rawError = pane.OpenError is { } openError
                ? ErrorMessage(openError)
                : FormatRefreshError(pane.RefreshError!.Value, retryKeyText);

            if (filterInHeader && pane.IsFilterActive)
            {
                var errorNoHint = pane.OpenError is { } oe ? ErrorMessage(oe) : ErrorMessage(pane.RefreshError!.Value);
                return FormatErrorAndFilterHeader(rawError, errorNoHint, pane.FilterQuery, pane.FilterMatchCount, width - TitlePaddingWidth, isLoading);
            }

            var minHeaderOffset = TerminalText.MeasureColumns(rawError) + TitlePaddingWidth;
            var fitting = candidates.Where(segment => segment.Offset >= minHeaderOffset).ToList();
            if (pane.MarkCount > 0)
                TryInsertMarkBadge(fitting, pane.MarkCount, pane.HiddenMarkCount, width, minHeaderOffset);

            var maxTitleWidth = fitting.Count > 0 ? Math.Max(0, fitting[0].Offset - TitlePaddingWidth) : width - TitlePaddingWidth;
            return new(TerminalText.Clip(rawError, maxTitleWidth), fitting);
        }

        if (filterInHeader && pane.IsFilterActive)
        {
            var filterCandidates = new List<PaneHeaderSegment>();
            if (pane.MarkCount > 0)
            {
                var minOffset = Math.Min(width - TitlePaddingWidth, TerminalText.MeasureColumns("Filter: · 0") + TitlePaddingWidth);
                TryInsertMarkBadge(filterCandidates, pane.MarkCount, pane.HiddenMarkCount, width, minOffset);
            }

            var filterMaxWidth = filterCandidates.Count > 0
                ? Math.Max(0, filterCandidates[0].Offset - TitlePaddingWidth)
                : width - TitlePaddingWidth;
            var filterTitle = FormatFilterBar(pane.FilterQuery, pane.FilterMatchCount, filterMaxWidth, includeNoMatchesLabel: true, isLoading: isLoading);
            return new(filterTitle, filterCandidates);
        }

        if (pane.MarkCount > 0)
            TryInsertMarkBadge(candidates, pane.MarkCount, pane.HiddenMarkCount, width, minOffset: TitlePaddingWidth + 4);

        var pathMaxWidth = candidates.Count > 0 ? Math.Max(0, candidates[0].Offset - TitlePaddingWidth) : width - TitlePaddingWidth;
        var pathTitle = pathMaxWidth > 0
            ? TerminalText.Clip(pane.LoadingPath ?? pane.Path, pathMaxWidth, keepEnd: true)
            : "";
        return new(pathTitle, candidates);
    }

    private static string FormatRefreshError(DirectoryReadError error, string? retryKeyText) =>
        string.IsNullOrEmpty(retryKeyText)
            ? ErrorMessage(error)
            : $"{ErrorMessage(error)} ({retryKeyText} retry)";

    public static string? Status(DirectoryPane pane) => pane switch
    {
        { LoadingPath: not null } => "Loading…",
        { ReadError: { } error } => ErrorMessage(error),
        { IsFilterActive: true, FilterMatchCount: 0 } => "No matches",
        { EntryCount: 0 } => "Directory is empty",
        _ => null
    };

    private static PaneHeaderLayout FormatErrorAndFilterHeader(
        string errorWithHint,
        string errorWithoutHint,
        string query,
        int matchCount,
        int maxWidth,
        bool isLoading)
    {
        if (maxWidth <= 0)
            return PaneHeaderLayout.Empty;

        const string separator = " · ";
        var sepCols = TerminalText.MeasureColumns(separator);
        var fullFilter = FormatFilterBar(query, matchCount, maxWidth, includeNoMatchesLabel: true, isLoading: isLoading);
        var fullFilterCols = TerminalText.MeasureColumns(fullFilter);

        if (TerminalText.MeasureColumns(errorWithHint) + sepCols + fullFilterCols <= maxWidth)
            return new($"{errorWithHint}{separator}{fullFilter}", []);

        if (TerminalText.MeasureColumns(errorWithoutHint) + sepCols + fullFilterCols <= maxWidth)
            return new($"{errorWithoutHint}{separator}{fullFilter}", []);

        var filterBudget = Math.Min(fullFilterCols, Math.Max(1, maxWidth - sepCols - Math.Min(TerminalText.MeasureColumns(errorWithoutHint), maxWidth / 2)));
        var clippedFilter = FormatFilterBar(query, matchCount, filterBudget, includeNoMatchesLabel: true, isLoading: isLoading);
        var errorBudget = Math.Max(0, maxWidth - sepCols - TerminalText.MeasureColumns(clippedFilter));
        if (errorBudget == 0)
            return new(FormatFilterBar(query, matchCount, maxWidth, includeNoMatchesLabel: true, isLoading: isLoading), []);

        return new($"{TerminalText.Clip(errorWithoutHint, errorBudget)}{separator}{clippedFilter}", []);
    }

    public static string FormatFilterBar(string query, int matchCount, int width, bool includeNoMatchesLabel = false, bool isLoading = false)
    {
        if (width <= 0)
            return "";

        var suffix = isLoading
            ? ""
            : $" · {(matchCount == 0 && includeNoMatchesLabel ? "No matches" : matchCount.ToString(CultureInfo.InvariantCulture))}";
        const string prefix = "Filter: ";

        var full = prefix + query + suffix;
        if (TerminalText.MeasureColumns(full) <= width)
            return full;

        var suffixCols = TerminalText.MeasureColumns(suffix);
        var queryCols = TerminalText.MeasureColumns(query);
        var minTailCols = queryCols > 0 ? TerminalText.LastGraphemeColumns(query) + 1 : 0;

        var prefixCols = TerminalText.MeasureColumns(prefix);
        var queryBudget = width - prefixCols - suffixCols;
        if (queryBudget >= 3 && CanShowTail(queryCols, minTailCols, queryBudget))
            return prefix + TerminalText.Clip(query, queryBudget, keepEnd: true) + suffix;

        const string compactPrefix = "Filter:";
        var compactQueryBudget = width - TerminalText.MeasureColumns(compactPrefix) - suffixCols;
        if (compactQueryBudget >= 2 && CanShowTail(queryCols, minTailCols, compactQueryBudget))
            return compactPrefix + TerminalText.Clip(query, compactQueryBudget, keepEnd: true) + suffix;

        if (width > suffixCols + 1 && CanShowTail(queryCols, minTailCols, width - suffixCols))
            return TerminalText.Clip(query, width - suffixCols, keepEnd: true) + suffix;

        return TerminalText.Clip(full, width, keepEnd: true);
    }

    private static bool CanShowTail(int queryCols, int minTailCols, int budget) =>
        budget >= queryCols || budget >= minTailCols;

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

    public static PaneRowParts FormatRowParts(
        PaneEntry entry,
        PaneColumnLayout layout,
        TimeZoneInfo? timeZone,
        ref long cachedUtcMinute,
        ref string cachedDate,
        bool isMarked = false)
    {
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
        if (layout.HasMetadataColumns && entry.Entry.IsDirectory && BranchLabel(entry) is not null)
        {
            nameBudget = dateText.Length > 0
                ? Math.Max(layout.NameWidth, layout.DateX - 2 - layout.NameX)
                : Math.Max(layout.NameWidth, layout.Width - 1 - layout.NameX);
        }

        var (prefix, name, label) = FormatNameCell(entry, nameBudget);
        return new(prefix, name, label, typeText, dateText, sizeText, isMarked);
    }

    public static string BuildRow(PaneRowParts parts, PaneColumnLayout layout, bool selected)
    {
        var lead = parts.IsMarked ? '*' : ' ';
        if (!layout.HasMetadataColumns)
        {
            var text = parts.Prefix + parts.Name + parts.Label;
            if (!selected)
                return text;

            var fill = Math.Max(0, layout.NameWidth - parts.NameCellWidth);
            return lead + text + new string(' ', fill);
        }

        var sb = new StringBuilder(layout.Width);
        if (selected)
            sb.Append(lead);

        sb.Append(parts.Prefix).Append(parts.Name).Append(parts.Label);
        var col = layout.NameX + parts.NameCellWidth;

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
            segments.Add(new(offset, text, sort.Column == PaneSortColumn.Size));
            leftmostOffset = offset;
        }

        if (layout.ShowDate)
        {
            var text = FormatColumnHeader(PaneSortColumn.Date, sort);
            var offset = layout.DateX - 1;
            segments.Add(new(offset, text, sort.Column == PaneSortColumn.Date));
            leftmostOffset = offset;
        }

        if (layout.ShowType)
        {
            var text = FormatColumnHeader(PaneSortColumn.Type, sort);
            var offset = layout.TypeX - 1;
            segments.Add(new(offset, text, sort.Column == PaneSortColumn.Type));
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
            segments.Add(new(preferredOffset, leftSlotText, !activeVisibleInRightColumns));
        else if (tightOffset >= minSlotOffset)
            segments.Add(new(tightOffset, leftSlotText, !activeVisibleInRightColumns));

        segments.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
        return segments;
    }

    private static void TryInsertMarkBadge(
        List<PaneHeaderSegment> segments,
        int markCount,
        int hiddenCount,
        int width,
        int minOffset)
    {
        var fullBadge = hiddenCount > 0
            ? string.Create(CultureInfo.InvariantCulture, $" {markCount} marked · {hiddenCount} hidden ")
            : string.Create(CultureInfo.InvariantCulture, $" {markCount} marked ");
        var compactBadge = hiddenCount > 0
            ? string.Create(CultureInfo.InvariantCulture, $" M{markCount} H{hiddenCount} ")
            : string.Create(CultureInfo.InvariantCulture, $" M{markCount} ");

        var fullCols = TerminalText.MeasureColumns(fullBadge);
        var compactCols = TerminalText.MeasureColumns(compactBadge);

        var anchor = segments.Count > 0 ? segments[0].Offset - 1 : width - 1;
        if (anchor - fullCols >= Math.Max(minOffset, MinOffsetBeforeHeaders))
        {
            segments.Insert(0, new(anchor - fullCols, fullBadge));
            return;
        }

        if (anchor - compactCols >= minOffset)
        {
            segments.Insert(0, new(anchor - compactCols, compactBadge));
            return;
        }

        // Narrow pane: drop sort column headers from left to right until the badge fits.
        while (segments.Count > 0)
        {
            segments.RemoveAt(0);
            anchor = segments.Count > 0 ? segments[0].Offset - 1 : width - 1;
            if (anchor - fullCols >= Math.Max(minOffset, MinOffsetBeforeHeaders))
            {
                segments.Insert(0, new(anchor - fullCols, fullBadge));
                return;
            }

            if (anchor - compactCols >= minOffset)
            {
                segments.Insert(0, new(anchor - compactCols, compactBadge));
                return;
            }
        }

        var edgeOffset = width - 1 - compactCols;
        if (edgeOffset >= 1)
        {
            segments.Add(new(edgeOffset, compactBadge));
            return;
        }

        var available = width - 2;
        if (available > 0)
            segments.Add(new(1, TerminalText.Clip(compactBadge.Trim(), available)));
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

    private static (string Prefix, string Name, string Label) FormatNameCell(PaneEntry entry, int contentWidth)
    {
        var suffix = entry.Entry.IsDirectory ? "\\" : "";

        if (entry.Depth == 0 && !entry.IsExpanded && entry.BranchError is null)
        {
            var text = TerminalText.Clip(entry.Entry.Name, contentWidth - suffix.Length) + suffix;
            return ("", text, "");
        }

        var indent = Math.Min(entry.Depth * IndentPerDepth, contentWidth / 2);
        var remaining = contentWidth - indent;
        var showMarker = entry.IsExpanded && remaining >= ExpandedMarker.Length + 1 + suffix.Length;
        var marker = showMarker ? ExpandedMarker : "";
        remaining -= marker.Length;

        var prefix = indent switch
        {
            0 => marker,
            IndentPerDepth when !showMarker => "  ",
            _ => new string(' ', indent) + marker
        };
        var (name, label) = FormatBody(entry.Entry.Name, suffix, BranchLabel(entry), remaining);
        return (prefix, name, label);
    }

    private static (string Name, string Label) FormatBody(string name, string suffix, string? label, int width)
    {
        if (label is null || width < MinWidthForInlineLabel)
            return (TerminalText.Clip(name, width - suffix.Length) + suffix, "");

        var fullName = name + suffix;
        var fullNameColumns = TerminalText.MeasureColumns(fullName);
        var labelColumns = TerminalText.MeasureColumns(label);
        if (fullNameColumns + LabelSeparator.Length + labelColumns <= width)
            return (fullName, LabelSeparator + label);

        var reservedForLabel = Math.Min(labelColumns, width / 2);
        var maxNameColumns = Math.Max(3, width - LabelSeparator.Length - reservedForLabel);
        var namePart = fullNameColumns <= maxNameColumns
            ? fullName
            : TerminalText.Clip(name, maxNameColumns - suffix.Length) + suffix;

        var labelBudget = width - TerminalText.MeasureColumns(namePart) - LabelSeparator.Length;
        var labelPart = TerminalText.Clip(label, labelBudget);
        return (namePart, labelPart.Length > 0 ? LabelSeparator + labelPart : "");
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

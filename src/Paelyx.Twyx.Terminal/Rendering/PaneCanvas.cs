using System.Drawing;
using System.Text;
using Terminal.Gui.ViewBase;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed class PaneCanvas(View view, TerminalTheme theme)
{
    private RowState[] _rows = [];
    private PaneColumnLayout _layout;

    private struct RowState
    {
        public int NameCols;
        public int TypeCols;
        public string? Type;
        public string? Date;
        public string? Size;
        public bool Marked;
        public bool Dimmed;
        public bool FullWidth;
    }

    public int RowCapacity => _rows.Length;
    public CursorHighlight? Highlight { get; private set; }

    public ClipScope BeginDraw(Rectangle bounds, bool resetRows, bool clearRows = false)
    {
        var clip = new ClipScope(view, bounds);
        if (resetRows)
        {
            Highlight = null;
            var rowCount = Math.Max(0, bounds.Height - 1);
            _rows = new RowState[rowCount];
            _layout = PaneColumnLayout.Create(bounds.Width);
            if (clearRows && rowCount > 0)
            {
                view.SetAttribute(theme.Text);
                view.FillRect(new(bounds.X, bounds.Y + 1, bounds.Width, rowCount), default(Rune));
            }
        }

        return clip;
    }

    public void DrawHeader(Rectangle bounds, PaneHeaderLayout header, bool redrawBorder)
    {
        if (redrawBorder)
        {
            view.SetAttribute(theme.Frame);
            view.AddStr(bounds.X, bounds.Y, new string('─', bounds.Width));
        }

        view.SetAttribute(theme.Title);
        if (header.Title.Length > 0)
            view.AddStr(bounds.X + 1, bounds.Y, $" {header.Title} ");

        foreach (var segment in header.Columns)
        {
            view.SetAttribute(segment.IsSorted ? theme.Accent : theme.Title);
            view.AddStr(bounds.X + segment.Offset, bounds.Y, segment.Text);
        }
    }

    public void DrawRow(Rectangle bounds, int row, string text, bool highlighted)
    {
        ClearRow(bounds, row);
        view.SetAttribute(highlighted ? theme.Cursor : theme.Text);
        var x = highlighted ? bounds.X : bounds.X + 1;
        view.AddStr(x, bounds.Y + row + 1, text);
        _rows[row] = highlighted
            ? new RowState { FullWidth = true }
            : new RowState { NameCols = TerminalText.MeasureColumns(text) };
    }

    public void DrawFilterBar(Rectangle bounds, string text, bool active)
    {
        ClearRow(bounds, row: 0);
        if (string.IsNullOrEmpty(text))
            return;

        var y = bounds.Y + 1;
        var x = bounds.X + 1;
        if (text.StartsWith("Filter:", StringComparison.Ordinal))
        {
            const string label = "Filter:";
            view.SetAttribute(active ? theme.Accent : theme.Title);
            view.AddStr(x, y, label);
            view.SetAttribute(active ? theme.Text : theme.Title);
            view.AddStr(x + label.Length, y, text[label.Length..]);
        }
        else
        {
            view.SetAttribute(active ? theme.Text : theme.Title);
            view.AddStr(x, y, text);
        }

        _rows[0] = new RowState { FullWidth = true };
    }

    public void DrawEntryRow(
        Rectangle bounds,
        int row,
        PaneColumnLayout layout,
        in PaneRowParts parts,
        Attribute nameAttribute,
        bool highlighted,
        bool dimmed = false)
    {
        if (highlighted)
        {
            var text = DirectoryPaneFormatter.BuildRow(parts, layout, selected: true);
            DrawRow(bounds, row, text, highlighted: true);
            // A narrow name or branch label can occupy the last cell, including
            // the trailing half of a wide grapheme.
            Highlight = text.EndsWith(' ') && bounds.Width >= 3
                ? new(bounds.Left, bounds.Right - 1, bounds.Y + row + 1)
                : null;
            return;
        }

        var y = bounds.Y + row + 1;
        var nameCols = parts.NameCellWidth;
        var prefixAttr = dimmed ? theme.ContextText : theme.Text;
        var labelAttr = dimmed ? theme.ContextText : theme.Text;
        var typeAttr = dimmed ? theme.ContextText : theme.Type;
        var dateAttr = dimmed ? theme.ContextText : theme.Date;
        var sizeAttr = dimmed ? theme.ContextText : theme.Size;

        if (!layout.HasMetadataColumns)
        {
            ClearRow(bounds, row);
            if (parts.IsMarked)
                DrawMarkCell(bounds.X, y, dimmed);
            if (nameCols > 0)
                DrawNameCell(bounds.X + layout.NameX, y, parts, nameAttribute, prefixAttr, labelAttr);
            _rows[row] = new RowState { NameCols = nameCols, Marked = parts.IsMarked, Dimmed = dimmed };
            return;
        }

        if (nameCols > layout.NameWidth)
        {
            // Inline branch label extended past NameWidth into empty Type/Size space.
            ClearRow(bounds, row);
            if (parts.IsMarked)
                DrawMarkCell(bounds.X, y, dimmed);
            if (nameCols > 0)
                DrawNameCell(bounds.X + layout.NameX, y, parts, nameAttribute, prefixAttr, labelAttr);
            if (layout.ShowDate && parts.Date.Length > 0)
            {
                view.SetAttribute(dateAttr);
                view.AddStr(bounds.X + layout.DateX, y, parts.Date);
            }

            _rows[row] = new RowState { FullWidth = true, Marked = parts.IsMarked, Dimmed = dimmed };
            return;
        }

        ref var state = ref _rows[row];

        if (state.FullWidth || state.Dimmed != dimmed)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(new(bounds.X, y, bounds.Width, 1), default(Rune));
            state = default;
            state.Dimmed = dimmed;
        }

        if (parts.IsMarked)
        {
            if (!state.Marked)
            {
                DrawMarkCell(bounds.X, y, dimmed);
                state.Marked = true;
            }
        }
        else if (state.Marked)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(new(bounds.X, y, 1, 1), default(Rune));
            state.Marked = false;
        }

        if (state.NameCols > 0)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(new(bounds.X + layout.NameX, y, state.NameCols, 1), default(Rune));
        }

        if (nameCols > 0)
            DrawNameCell(bounds.X + layout.NameX, y, parts, nameAttribute, prefixAttr, labelAttr);
        state.NameCols = nameCols;

        if (layout.ShowType && !string.Equals(state.Type, parts.Type, StringComparison.Ordinal))
        {
            if (state.TypeCols > 0)
            {
                view.SetAttribute(theme.Text);
                view.FillRect(new(bounds.X + layout.TypeX, y, state.TypeCols, 1), default(Rune));
            }

            if (parts.Type.Length > 0)
            {
                view.SetAttribute(typeAttr);
                view.AddStr(bounds.X + layout.TypeX, y, parts.Type);
                state.TypeCols = TerminalText.MeasureColumns(parts.Type);
            }
            else
            {
                state.TypeCols = 0;
            }

            state.Type = parts.Type;
        }

        if (layout.ShowDate && !string.Equals(state.Date, parts.Date, StringComparison.Ordinal))
        {
            if (parts.Date.Length > 0)
            {
                view.SetAttribute(dateAttr);
                view.AddStr(bounds.X + layout.DateX, y, parts.Date);
            }
            else if (!string.IsNullOrEmpty(state.Date))
            {
                view.SetAttribute(theme.Text);
                view.FillRect(new(bounds.X + layout.DateX, y, layout.DateWidth, 1), default(Rune));
            }

            state.Date = parts.Date;
        }

        if (layout.ShowSize && !string.Equals(state.Size, parts.Size, StringComparison.Ordinal))
        {
            if (!string.IsNullOrEmpty(state.Size))
            {
                view.SetAttribute(theme.Text);
                view.FillRect(new(bounds.X + layout.SizeX, y, layout.SizeWidth, 1), default(Rune));
            }

            if (parts.Size.Length > 0)
            {
                var sizeCols = TerminalText.MeasureColumns(parts.Size);
                view.SetAttribute(sizeAttr);
                view.AddStr(bounds.X + layout.SizeX + layout.SizeWidth - sizeCols, y, parts.Size);
            }

            state.Size = parts.Size;
        }
    }

    private void DrawMarkCell(int x, int y, bool dimmed = false)
    {
        view.SetAttribute(dimmed ? theme.ContextText : theme.Accent);
        view.AddRune(x, y, new Rune('*'));
    }

    private void DrawNameCell(int x, int y, in PaneRowParts parts, Attribute nameAttribute, Attribute prefixAttribute, Attribute labelAttribute)
    {
        if (parts.Prefix.Length > 0)
        {
            view.SetAttribute(prefixAttribute);
            view.AddStr(x, y, parts.Prefix);
            x += parts.Prefix.Length;
        }

        if (parts.Name.Length > 0)
        {
            view.SetAttribute(nameAttribute);
            view.AddStr(x, y, parts.Name);
        }

        if (parts.Label.Length > 0)
        {
            view.SetAttribute(labelAttribute);
            view.AddStr(x + TerminalText.MeasureColumns(parts.Name), y, parts.Label);
        }
    }

    public void ClearRowsFrom(Rectangle bounds, int startRow)
    {
        for (var row = startRow; row < _rows.Length; row++)
            ClearRow(bounds, row);
    }

    private void ClearRow(Rectangle bounds, int row)
    {
        ref var state = ref _rows[row];
        var y = bounds.Y + row + 1;
        if (Highlight?.Row == y)
            Highlight = null;

        if (state.FullWidth)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(new(bounds.X, y, bounds.Width, 1), default(Rune));
            state = default;
            return;
        }

        var hasAny = state.Marked ||
                     state.NameCols > 0 ||
                     state.TypeCols > 0 ||
                     !string.IsNullOrEmpty(state.Date) ||
                     !string.IsNullOrEmpty(state.Size);
        if (!hasAny)
            return;

        // Clear before writing: the second cell of a new wide glyph must also be blank.
        view.SetAttribute(theme.Text);
        if (state.NameCols > 0)
            view.FillRect(new(bounds.X, y, Math.Min(bounds.Width, 1 + state.NameCols), 1), default(Rune));
        else if (state.Marked)
            view.FillRect(new(bounds.X, y, 1, 1), default(Rune));
        if (state.TypeCols > 0 && _layout.ShowType)
            view.FillRect(new(bounds.X + _layout.TypeX, y, state.TypeCols, 1), default(Rune));
        if (!string.IsNullOrEmpty(state.Date) && _layout.ShowDate)
            view.FillRect(new(bounds.X + _layout.DateX, y, _layout.DateWidth, 1), default(Rune));
        if (!string.IsNullOrEmpty(state.Size) && _layout.ShowSize)
            view.FillRect(new(bounds.X + _layout.SizeX, y, _layout.SizeWidth, 1), default(Rune));

        state = default;
    }
}

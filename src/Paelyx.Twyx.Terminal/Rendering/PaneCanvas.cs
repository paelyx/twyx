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
        public bool FullWidth;
    }

    public int RowCapacity => _rows.Length;

    public ClipScope BeginDraw(Rectangle bounds, bool resetRows)
    {
        if (resetRows)
        {
            _rows = new RowState[Math.Max(0, bounds.Height - 1)];
            _layout = PaneColumnLayout.Create(bounds.Width);
        }

        return new ClipScope(view, bounds);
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
            view.AddStr(bounds.X + segment.Offset, bounds.Y, segment.Text);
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

    public void DrawEntryRow(
        Rectangle bounds,
        int row,
        PaneColumnLayout layout,
        PaneRowParts parts,
        Attribute nameAttribute,
        bool highlighted)
    {
        if (highlighted)
        {
            DrawRow(bounds, row, DirectoryPaneFormatter.BuildRow(parts, layout, selected: true), highlighted: true);
            return;
        }

        var y = bounds.Y + row + 1;
        var nameCols = TerminalText.MeasureColumns(parts.Name);

        if (!layout.HasMetadataColumns)
        {
            ClearRow(bounds, row);
            if (parts.Name.Length > 0)
                DrawNameCell(bounds.X + layout.NameX, y, parts, nameAttribute);
            _rows[row] = new RowState { NameCols = nameCols };
            return;
        }

        if (nameCols > layout.NameWidth)
        {
            // Inline branch label extended past NameWidth into empty Type/Size space.
            ClearRow(bounds, row);
            if (parts.Name.Length > 0)
                DrawNameCell(bounds.X + layout.NameX, y, parts, nameAttribute);
            if (layout.ShowDate && parts.Date.Length > 0)
            {
                view.SetAttribute(theme.Date);
                view.AddStr(bounds.X + layout.DateX, y, parts.Date);
            }

            _rows[row] = new RowState { FullWidth = true };
            return;
        }

        ref var state = ref _rows[row];

        if (state.FullWidth)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(new(bounds.X, y, bounds.Width, 1), default(Rune));
            state = default;
        }

        if (state.NameCols > 0)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(new(bounds.X + layout.NameX, y, state.NameCols, 1), default(Rune));
        }

        if (parts.Name.Length > 0)
            DrawNameCell(bounds.X + layout.NameX, y, parts, nameAttribute);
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
                view.SetAttribute(theme.Type);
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
                view.SetAttribute(theme.Date);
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
                view.SetAttribute(theme.Size);
                view.AddStr(bounds.X + layout.SizeX + layout.SizeWidth - sizeCols, y, parts.Size);
            }

            state.Size = parts.Size;
        }
    }

    private void DrawNameCell(int x, int y, PaneRowParts parts, Attribute nameAttribute)
    {
        var nameStart = parts.NameStart;
        var nameLength = parts.EffectiveNameLength;

        if (nameStart == 0 && nameLength == parts.Name.Length)
        {
            view.SetAttribute(nameAttribute);
            view.AddStr(x, y, parts.Name);
            return;
        }

        var offset = 0;
        if (nameStart > 0)
        {
            var prefix = parts.Name[..nameStart];
            view.SetAttribute(theme.Text);
            view.AddStr(x, y, prefix);
            offset += TerminalText.MeasureColumns(prefix);
        }

        if (nameLength > 0)
        {
            var name = parts.Name.Substring(nameStart, nameLength);
            view.SetAttribute(nameAttribute);
            view.AddStr(x + offset, y, name);
            offset += TerminalText.MeasureColumns(name);
        }

        var tailStart = nameStart + nameLength;
        if (tailStart < parts.Name.Length)
        {
            view.SetAttribute(theme.Text);
            view.AddStr(x + offset, y, parts.Name[tailStart..]);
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

        if (state.FullWidth)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(new(bounds.X, y, bounds.Width, 1), default(Rune));
            state = default;
            return;
        }

        var hasAny = state.NameCols > 0 ||
                     state.TypeCols > 0 ||
                     !string.IsNullOrEmpty(state.Date) ||
                     !string.IsNullOrEmpty(state.Size);
        if (!hasAny)
            return;

        // Clear before writing: the second cell of a new wide glyph must also be blank.
        view.SetAttribute(theme.Text);
        if (state.NameCols > 0)
            view.FillRect(new(bounds.X, y, Math.Min(bounds.Width, 1 + state.NameCols), 1), default(Rune));
        if (state.TypeCols > 0 && _layout.ShowType)
            view.FillRect(new(bounds.X + _layout.TypeX, y, state.TypeCols, 1), default(Rune));
        if (!string.IsNullOrEmpty(state.Date) && _layout.ShowDate)
            view.FillRect(new(bounds.X + _layout.DateX, y, _layout.DateWidth, 1), default(Rune));
        if (!string.IsNullOrEmpty(state.Size) && _layout.ShowSize)
            view.FillRect(new(bounds.X + _layout.SizeX, y, _layout.SizeWidth, 1), default(Rune));

        state = default;
    }
}

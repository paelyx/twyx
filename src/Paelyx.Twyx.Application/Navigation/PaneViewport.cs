namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneViewport
{
    public int? Cursor { get; private set; }
    public int Top { get; private set; }
    public int Rows { get; set; }

    public void Reset(bool hasEntries)
    {
        Cursor = hasEntries ? 0 : null;
        Top = 0;
    }

    public void SetSelection(int? cursor, int top)
    {
        Cursor = cursor;
        Top = top;
    }

    public void MoveTo(int cursor, int rows)
    {
        Cursor = cursor;
        EnsureCursorInView(rows);
    }

    public void MoveToAndEnsureVisible(int cursor, int entryCount, int rows)
    {
        Cursor = cursor;
        EnsureVisible(entryCount, rows);
    }

    public void Move(NavigationCommand command, int entryCount, int rows)
    {
        if (rows <= 0 || Cursor is not int index)
            return;

        var last = entryCount - 1;
        var delta = command switch
        {
            NavigationCommand.Up => -1,
            NavigationCommand.Down => 1,
            NavigationCommand.Home => -index,
            NavigationCommand.End => last - index,
            NavigationCommand.PageUp => -rows,
            NavigationCommand.PageDown => rows,
            _ => 0
        };

        Cursor = Math.Clamp(index + delta, 0, last);

        if (command is NavigationCommand.PageUp or NavigationCommand.PageDown)
            Top += delta;

        if (command is NavigationCommand.Up or NavigationCommand.Down)
            EnsureCursorInView(rows);
        else
            EnsureVisible(entryCount, rows);
    }

    public void AdjustForBranchInsertion(int branchRow, int insertedRows)
    {
        if (insertedRows <= 0 || Cursor is not int cursor)
            return;

        if (branchRow < cursor)
        {
            Cursor = cursor + insertedRows;
            Top += insertedRows;
            EnsureCursorInView(Rows);
        }
        else if (branchRow == cursor)
        {
            if (Rows >= 2 && cursor + 1 >= Top + Rows)
                Top = cursor + 2 - Rows;
            EnsureCursorInView(Rows);
        }
    }

    public void EnsureCursorInView(int rows)
    {
        if (rows <= 0 || Cursor is not int index)
            return;

        var first = Math.Max(0, index - rows + 1);
        Top = Math.Clamp(Top, first, index);
    }

    public void EnsureVisible(int entryCount, int rows)
    {
        Rows = rows;
        if (rows <= 0 || Cursor is not int index)
            return;

        var first = Math.Max(0, index - rows + 1);
        var last = Math.Min(index, Math.Max(0, entryCount - rows));
        Top = Math.Clamp(Top, first, last);
    }
}

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneViewport
{
    public bool ParentSelected { get; private set; }
    public int? Cursor { get; private set; }
    public int Top { get; private set; }
    public int ContentRows { get; set; }

    public void Reset(bool hasEntries, bool hasParent)
    {
        if (hasEntries)
        {
            ParentSelected = false;
            Cursor = 0;
        }
        else if (hasParent)
        {
            ParentSelected = true;
            Cursor = null;
        }
        else
        {
            ParentSelected = false;
            Cursor = null;
        }

        Top = 0;
    }

    public void EnsureParentSelected()
    {
        ParentSelected = true;
        Cursor = null;
        Top = 0;
    }

    public void SetSelection(int? cursor, int top)
    {
        ParentSelected = false;
        Cursor = cursor;
        Top = top;
    }

    public void MoveTo(int cursor, int entryRows)
    {
        ParentSelected = false;
        Cursor = cursor;
        EnsureCursorInView(entryRows);
    }

    public void MoveToAndEnsureVisible(int cursor, int entryCount, int entryRows)
    {
        ParentSelected = false;
        Cursor = cursor;
        EnsureVisible(entryCount, entryRows);
    }

    public void MoveToMatchWithContext(int matchIndex, int entryCount, int entryRows, PaneProjection projection)
    {
        ParentSelected = false;
        Cursor = matchIndex;
        EnsureVisibleWithContext(matchIndex, entryCount, entryRows, projection);
    }

    public void EnsureVisibleWithContext(int matchIndex, int entryCount, int entryRows, PaneProjection projection)
    {
        if (entryRows <= 0)
            return;

        var first = Math.Max(0, matchIndex - entryRows + 1);
        var contextStart = projection.FindContextStart(matchIndex);
        var preferredTop = Math.Max(first, contextStart);
        var last = Math.Min(preferredTop, Math.Max(0, entryCount - entryRows));
        Top = Math.Clamp(Top, first, last);
    }

    public void MoveFiltered(NavigationCommand command, int entryCount, int contentRows, PaneProjection projection)
    {
        if (contentRows <= 0 || entryCount <= 0 || Cursor is not int index)
            return;

        var entryRows = DirectoryPane.EffectiveEntryRows(contentRows, hasParent: false, hasFilterBar: true);
        var pageStep = Math.Max(1, entryRows);

        switch (command)
        {
            case NavigationCommand.Up:
                if (projection.FindNextEligible(index, -1) is int prev)
                    MoveToMatchWithContext(prev, entryCount, entryRows, projection);
                return;
            case NavigationCommand.Down:
                if (projection.FindNextEligible(index, 1) is int next)
                    MoveTo(next, entryRows);
                return;
            case NavigationCommand.Home:
                if (projection.FindNextEligible(-1, 1) is int first)
                    MoveToMatchWithContext(first, entryCount, entryRows, projection);
                return;
            case NavigationCommand.End:
                if (projection.FindNextEligible(entryCount, -1) is int last)
                    MoveToAndEnsureVisible(last, entryCount, entryRows);
                return;
            case NavigationCommand.PageUp:
                {
                    var targetRow = Math.Max(0, index - pageStep);
                    var candidate = projection.FindNextEligible(targetRow + 1, -1);
                    if (candidate is null || candidate.Value >= index)
                        candidate = projection.FindNextEligible(index, -1);
                    if (candidate is int pagePrev)
                    {
                        ParentSelected = false;
                        Cursor = pagePrev;
                        Top = Math.Max(0, Top - pageStep);
                        EnsureVisibleWithContext(pagePrev, entryCount, entryRows, projection);
                    }
                    return;
                }
            case NavigationCommand.PageDown:
                {
                    var targetRow = Math.Min(entryCount - 1, index + pageStep);
                    var candidate = projection.FindNextEligible(targetRow - 1, 1);
                    if (candidate is null || candidate.Value <= index)
                        candidate = projection.FindNextEligible(index, 1);
                    if (candidate is int pageNext)
                    {
                        ParentSelected = false;
                        Cursor = pageNext;
                        Top += pageStep;
                        EnsureVisible(entryCount, entryRows);
                    }
                    return;
                }
        }
    }

    public void Move(NavigationCommand command, int entryCount, bool hasParent, int contentRows)
    {
        if (contentRows <= 0)
            return;

        var entryRows = DirectoryPane.EffectiveEntryRows(contentRows, hasParent);
        if (ParentSelected)
        {
            if (entryCount <= 0)
                return;

            switch (command)
            {
                case NavigationCommand.Down:
                    ParentSelected = false;
                    Cursor = 0;
                    Top = 0;
                    break;
                case NavigationCommand.End:
                    ParentSelected = false;
                    Cursor = entryCount - 1;
                    EnsureVisible(entryCount, entryRows);
                    break;
                case NavigationCommand.PageDown:
                    ParentSelected = false;
                    Cursor = Math.Clamp(entryRows - 1, 0, entryCount - 1);
                    EnsureVisible(entryCount, entryRows);
                    break;
            }

            return;
        }

        if (Cursor is not int index || entryCount <= 0)
            return;

        var last = entryCount - 1;
        switch (command)
        {
            case NavigationCommand.Up:
                if (index == 0 && hasParent)
                {
                    EnsureParentSelected();
                    return;
                }

                Cursor = Math.Clamp(index - 1, 0, last);
                EnsureCursorInView(entryRows);
                return;
            case NavigationCommand.Down:
                Cursor = Math.Clamp(index + 1, 0, last);
                EnsureCursorInView(entryRows);
                return;
            case NavigationCommand.Home:
                if (hasParent)
                {
                    EnsureParentSelected();
                    return;
                }

                Cursor = 0;
                EnsureVisible(entryCount, entryRows);
                return;
            case NavigationCommand.End:
                Cursor = last;
                EnsureVisible(entryCount, entryRows);
                return;
            case NavigationCommand.PageUp:
                if (hasParent && index - entryRows < 0)
                {
                    EnsureParentSelected();
                    return;
                }

                Cursor = Math.Clamp(index - entryRows, 0, last);
                Top -= entryRows;
                EnsureVisible(entryCount, entryRows);
                return;
            case NavigationCommand.PageDown:
                Cursor = Math.Clamp(index + entryRows, 0, last);
                Top += entryRows;
                EnsureVisible(entryCount, entryRows);
                return;
        }
    }

    public void AdjustForBranchInsertion(int branchRow, int insertedRows, int entryRows)
    {
        if (insertedRows <= 0 || ParentSelected || Cursor is not int cursor)
            return;

        if (branchRow < cursor)
        {
            Cursor = cursor + insertedRows;
            Top += insertedRows;
            EnsureCursorInView(entryRows);
        }
        else if (branchRow == cursor)
        {
            if (entryRows >= 2 && cursor + 1 >= Top + entryRows)
                Top = cursor + 2 - entryRows;
            EnsureCursorInView(entryRows);
        }
    }

    public void EnsureCursorInView(int entryRows)
    {
        if (ParentSelected || entryRows <= 0 || Cursor is not int index)
            return;

        var first = Math.Max(0, index - entryRows + 1);
        Top = Math.Clamp(Top, first, index);
    }

    public void EnsureVisible(int entryCount, int entryRows)
    {
        if (ParentSelected || entryRows <= 0 || Cursor is not int index)
            return;

        var first = Math.Max(0, index - entryRows + 1);
        var last = Math.Min(index, Math.Max(0, entryCount - entryRows));
        Top = Math.Clamp(Top, first, last);
    }
}

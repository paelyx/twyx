using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class KeyHintsFormatter
{
    private static readonly KeyAction[] PrimaryPaneActions =
    [
        KeyAction.Rename,
        KeyAction.Copy,
        KeyAction.Move,
        KeyAction.NewFolder,
        KeyAction.Recycle,
        KeyAction.DeletePermanently,
        KeyAction.NewFile,
        KeyAction.GoToPath
    ];

    private static readonly KeyAction[] SecondaryPaneActions =
    [
        KeyAction.ToggleMark,
        KeyAction.ShowKeybindings,
        KeyAction.CopyFullPath,
        KeyAction.CopyName,
        KeyAction.CopyFiles,
        KeyAction.CutFiles,
        KeyAction.PasteFiles,
        KeyAction.ToggleMarkAndAdvance,
        KeyAction.ToggleMarkAndRetreat,
        KeyAction.SortByName,
        KeyAction.SortByType,
        KeyAction.SortByDate,
        KeyAction.SortBySize,
        KeyAction.ShowFavorites,
        KeyAction.AddFavorite,
        KeyAction.PinTab,
        KeyAction.PreviousTab,
        KeyAction.NextTab,
        KeyAction.GoToTabHome,
        KeyAction.CloseTab,
        KeyAction.OpenInRightPane,
        KeyAction.OpenInLeftPane,
        KeyAction.HistoryBack,
        KeyAction.HistoryForward
    ];

    private static readonly KeyAction[] PrimaryFilterActions =
    [
        KeyAction.FilterClear,
        KeyAction.FilterBackspace,
        KeyAction.Rename,
        KeyAction.Copy,
        KeyAction.Move,
        KeyAction.NewFolder,
        KeyAction.Recycle,
        KeyAction.DeletePermanently,
        KeyAction.NewFile,
        KeyAction.GoToPath
    ];

    private static readonly KeyAction[] SecondaryFilterActions =
    [
        KeyAction.ShowKeybindings,
        KeyAction.CopyFullPath,
        KeyAction.CopyName,
        KeyAction.CopyFiles,
        KeyAction.CutFiles,
        KeyAction.PasteFiles,
        KeyAction.ToggleMarkAndAdvance,
        KeyAction.ToggleMarkAndRetreat,
        KeyAction.SortByName,
        KeyAction.SortByType,
        KeyAction.SortByDate,
        KeyAction.SortBySize,
        KeyAction.ShowFavorites,
        KeyAction.AddFavorite,
        KeyAction.PinTab,
        KeyAction.PreviousTab,
        KeyAction.NextTab,
        KeyAction.GoToTabHome,
        KeyAction.CloseTab,
        KeyAction.OpenInRightPane,
        KeyAction.OpenInLeftPane,
        KeyAction.HistoryBack,
        KeyAction.HistoryForward
    ];

    public static KeyHint[] Format(
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> available,
        int width,
        InputContext context = InputContext.Pane)
    {
        if (width <= 0)
            return [];

        if (context == InputContext.DriveSelector)
            return FormatDriveSelector(bindings, width);

        var primaryActions = context == InputContext.Filter ? PrimaryFilterActions : PrimaryPaneActions;
        var secondaryActions = context == InputContext.Filter ? SecondaryFilterActions : SecondaryPaneActions;
        var primary = CollectEntries(bindings, context, primaryActions, available);
        var secondary = CollectEntries(bindings, context, secondaryActions, available);
        if (primary.Count == 0 && secondary.Count == 0)
            return [];

        // Try fitting all entries (primary + secondary) at progressively tighter tiers,
        // preserving full priority of existing file operations on narrower screens.
        var all = new List<HintEntry>(primary.Count + secondary.Count);
        all.AddRange(primary);
        all.AddRange(secondary);

        if (TryFit(all, width) is { } allFull)
            return allFull;

        // Next, try dropping secondary entries from the end while keeping primary operations intact.
        for (var extra = secondary.Count - 1; extra >= 0; extra--)
        {
            var subsetCount = primary.Count + extra;
            if (subsetCount == 0)
                break;

            if (TryFit(all, width, subsetCount) is { } fitted)
                return fitted;
        }

        // Finally, drop primary entries from the end at the shortest tier without cutting keys.
        for (var count = primary.Count - 1; count >= 1; count--)
        {
            if (Fit(all, LabelTier.Short, 1, count, width) is { } candidate)
                return candidate;
        }

        return [];
    }

    private static KeyHint[] FormatDriveSelector(CommandKeyBindings bindings, int width)
    {
        var entries = new List<HintEntry>(5);

        var prev = bindings.GetPrimaryGesture(InputContext.DriveSelector, KeyAction.DrivePrevious)?.Format();
        var next = bindings.GetPrimaryGesture(InputContext.DriveSelector, KeyAction.DriveNext)?.Format();
        if (prev is not null && next is not null)
            entries.Add(new($"{prev}/{next}", "Select drive", "Select", "Sel"));
        else if (prev is not null)
            entries.Add(new(prev, "Prev drive", "Prev", "Prev"));
        else if (next is not null)
            entries.Add(new(next, "Next drive", "Next", "Next"));

        if (bindings.GetPrimaryGesture(InputContext.DriveSelector, KeyAction.DriveConfirm) is { } confirm)
            entries.Add(new(confirm.Format(), "Open", "Open", "Open"));

        if (FormatDriveJumpKey(bindings) is { } jumpKey)
            entries.Add(new(jumpKey, "Jump", "Jump", "Jump"));

        if (bindings.GetPrimaryGesture(InputContext.DriveSelector, KeyAction.DriveCancel) is { } cancel)
            entries.Add(new(cancel.Format(), "Cancel", "Cancel", "Cancel"));

        if (bindings.GetPrimaryGesture(InputContext.DriveSelector, KeyAction.ShowKeybindings) is { } help)
            entries.Add(new(help.Format(), "Help", "Help", "Help"));

        if (entries.Count == 0)
            return [];

        if (TryFit(entries, width) is { } fitted)
            return fitted;

        for (var count = entries.Count - 1; count >= 1; count--)
        {
            if (Fit(entries, LabelTier.Short, 1, count, width) is { } candidate)
                return candidate;
        }

        return [];
    }

    private static string? FormatDriveJumpKey(CommandKeyBindings bindings)
    {
        var matchedLetters = new bool[26];
        var matchedCount = 0;
        var customGestures = new List<string>();
        var seenCustom = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < 26; i++)
        {
            var action = (KeyAction)((int)KeyAction.DriveA + i);
            if (bindings.GetPrimaryGesture(InputContext.DriveSelector, action) is not { } gesture)
                continue;

            var expectedDefault = new KeyGesture((KeyCode)('A' + i));
            if (gesture == expectedDefault)
            {
                matchedLetters[i] = true;
                matchedCount++;
            }
            else
            {
                var formatted = gesture.Format();
                if (seenCustom.Add(formatted))
                    customGestures.Add(formatted);
            }
        }

        if (matchedCount == 26 && customGestures.Count == 0)
            return "A-Z";

        if (matchedCount == 0 && customGestures.Count == 0)
            return null;

        var segments = new List<string>(4);
        for (var i = 0; i < 26; i++)
        {
            if (!matchedLetters[i])
                continue;

            var start = i;
            while (i + 1 < 26 && matchedLetters[i + 1])
                i++;

            var startChar = (char)('A' + start);
            var endChar = (char)('A' + i);
            segments.Add(start == i ? startChar.ToString() : $"{startChar}-{endChar}");
        }

        segments.AddRange(customGestures);

        // Keep the short bar honest and compact; highly fragmented setups rely on F1 Help.
        return segments.Count <= 3 ? string.Join(',', segments) : null;
    }

    private static List<HintEntry> CollectEntries(
        CommandKeyBindings bindings,
        InputContext context,
        KeyAction[] actions,
        IReadOnlySet<FileCommand> available)
    {
        var entries = new List<HintEntry>(actions.Length);
        foreach (var action in actions)
        {
            var descriptor = KeyActionCatalog.GetDescriptor(action);
            if (descriptor.FileCommand is { } required && !available.Contains(required))
                continue;

            if (bindings.GetPrimaryGesture(context, action) is not { } gesture)
                continue;

            var label = descriptor.HintLabel ?? descriptor.Description;
            var compact = descriptor.HintCompactLabel ?? label;
            var shortLabel = descriptor.HintShortLabel ?? compact;
            entries.Add(new(gesture.Format(), label, compact, shortLabel));
        }

        return entries;
    }

    private static KeyHint[]? TryFit(List<HintEntry> entries, int width, int? countOverride = null)
    {
        var count = countOverride ?? entries.Count;
        if (count <= 0)
            return null;

        return Fit(entries, LabelTier.Full, 3, count, width)
            ?? Fit(entries, LabelTier.Compact, 2, count, width)
            ?? Fit(entries, LabelTier.Short, 2, count, width);
    }

    private enum LabelTier { Full, Compact, Short }

    private readonly record struct HintEntry(string Key, string Full, string Compact, string Short);

    private static KeyHint[]? Fit(List<HintEntry> entries, LabelTier tier, int maxGap, int count, int width)
    {
        // Reserve the leading space and one space between each shortcut and its label.
        var remaining = width - 1 - count;
        var hints = new KeyHint[count];
        for (var i = 0; i < count; i++)
        {
            var entry = entries[i];
            var label = tier switch
            {
                LabelTier.Full => entry.Full,
                LabelTier.Compact => entry.Compact,
                _ => entry.Short
            };
            remaining -= TerminalText.MeasureColumns(entry.Key) + TerminalText.MeasureColumns(label);
            if (remaining < count - 1)
                return null;

            hints[i] = new(1, entry.Key, label);
        }

        if (count > 1)
        {
            var gap = Math.Min(maxGap, remaining / (count - 1));
            for (var i = 1; i < count; i++)
                hints[i] = hints[i] with { Gap = gap };
        }

        return hints;
    }
}

using Paelyx.Twyx.Terminal.Input;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class KeyHintsFormatter
{
    private static readonly KeyHintDefinition[] PrimaryPaneDefinitions =
    [
        new(KeyAction.Rename, "Rename", "Rename", "Ren", FileCommand.Rename),
        new(KeyAction.Copy, "Copy", "Copy", "Cp", FileCommand.Copy),
        new(KeyAction.Move, "Move", "Move", "Mv", FileCommand.Move),
        new(KeyAction.NewFolder, "New folder", "Folder", "Folder", FileCommand.NewFolder),
        new(KeyAction.Recycle, "Recycle", "Recycle", "Rec", FileCommand.Recycle),
        new(KeyAction.DeletePermanently, "Delete", "Delete", "Del", FileCommand.DeletePermanently),
        new(KeyAction.NewFile, "New file", "File", "File", FileCommand.NewFile),
        new(KeyAction.GoToPath, "Go to path", "Path", "Path", FileCommand.GoToPath)
    ];

    private static readonly KeyHintDefinition[] SecondaryPaneDefinitions =
    [
        new(KeyAction.ShowKeybindings, "Help", "Help", "Help"),
        new(KeyAction.SortByName, "Sort name", "Name", "Name"),
        new(KeyAction.SortByType, "Sort type", "Type", "Type"),
        new(KeyAction.SortByDate, "Sort date", "Date", "Date"),
        new(KeyAction.SortBySize, "Sort size", "Size", "Size")
    ];

    public static string Format(
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> available,
        int width,
        InputContext context = InputContext.Pane)
    {
        if (width <= 0)
            return "";

        if (context == InputContext.DriveSelector)
            return FormatDriveSelector(bindings, width);

        var primary = CollectEntries(bindings, InputContext.Pane, PrimaryPaneDefinitions, available);
        var secondary = CollectEntries(bindings, InputContext.Pane, SecondaryPaneDefinitions, available);
        if (primary.Count == 0 && secondary.Count == 0)
            return "";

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
            var candidate = Join(all, LabelTier.Short, " ", count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        return "";
    }

    private static string FormatDriveSelector(CommandKeyBindings bindings, int width)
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

        if (HasAnyDriveLetterBinding(bindings))
            entries.Add(new("A-Z", "Jump", "Jump", "Jump"));

        if (bindings.GetPrimaryGesture(InputContext.DriveSelector, KeyAction.DriveCancel) is { } cancel)
            entries.Add(new(cancel.Format(), "Cancel", "Cancel", "Cancel"));

        if (bindings.GetPrimaryGesture(InputContext.DriveSelector, KeyAction.ShowKeybindings) is { } help)
            entries.Add(new(help.Format(), "Help", "Help", "Help"));

        if (entries.Count == 0)
            return "";

        if (TryFit(entries, width) is { } fitted)
            return fitted;

        for (var count = entries.Count - 1; count >= 1; count--)
        {
            var candidate = Join(entries, LabelTier.Short, " ", count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        return "";
    }

    private static bool HasAnyDriveLetterBinding(CommandKeyBindings bindings)
    {
        for (var i = 0; i < 26; i++)
        {
            var action = (KeyAction)((int)KeyAction.DriveA + i);
            if (bindings.GetPrimaryGesture(InputContext.DriveSelector, action) is not null)
                return true;
        }

        return false;
    }

    private static List<HintEntry> CollectEntries(
        CommandKeyBindings bindings,
        InputContext context,
        KeyHintDefinition[] definitions,
        IReadOnlySet<FileCommand> available)
    {
        var entries = new List<HintEntry>(definitions.Length);
        foreach (var def in definitions)
        {
            if (def.RequiredFileCommand is { } required && !available.Contains(required))
                continue;

            if (bindings.GetPrimaryGesture(context, def.Action) is not { } gesture)
                continue;

            entries.Add(new(gesture.Format(), def.Label, def.CompactLabel, def.ShortLabel));
        }

        return entries;
    }

    private static string? TryFit(List<HintEntry> entries, int width, int? countOverride = null)
    {
        var count = countOverride ?? entries.Count;
        if (count <= 0)
            return null;

        foreach (var separator in new[] { "   ", "  ", " " })
        {
            var candidate = Join(entries, LabelTier.Full, separator, count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        foreach (var separator in new[] { "  ", " " })
        {
            var candidate = Join(entries, LabelTier.Compact, separator, count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        foreach (var separator in new[] { "  ", " " })
        {
            var candidate = Join(entries, LabelTier.Short, separator, count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        return null;
    }

    private enum LabelTier { Full, Compact, Short }

    private readonly record struct HintEntry(string Key, string Full, string Compact, string Short);

    private static string Join(
        List<HintEntry> entries,
        LabelTier tier,
        string separator,
        int count)
    {
        var items = new string[count];
        for (var i = 0; i < count; i++)
        {
            var entry = entries[i];
            var label = tier switch
            {
                LabelTier.Full => entry.Full,
                LabelTier.Compact => entry.Compact,
                _ => entry.Short
            };
            items[i] = $"{entry.Key} {label}";
        }

        return " " + string.Join(separator, items);
    }
}

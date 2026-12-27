using Paelyx.Twyx.Terminal.Input;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class KeyHintsFormatter
{
    private static readonly KeyHintDefinition[] Definitions =
    [
        new(FileCommand.Rename, "Rename", "Rename", "Ren"),
        new(FileCommand.Copy, "Copy", "Copy", "Cp"),
        new(FileCommand.Move, "Move", "Move", "Mv"),
        new(FileCommand.NewFolder, "New folder", "Folder", "Folder"),
        new(FileCommand.Recycle, "Recycle", "Recycle", "Rec"),
        new(FileCommand.DeletePermanently, "Delete", "Delete", "Del"),
        new(FileCommand.NewFile, "New file", "File", "File"),
        new(FileCommand.GoToPath, "Go to path", "Path", "Path")
    ];

    public static string Format(CommandKeyBindings bindings, IReadOnlySet<FileCommand> available, int width)
    {
        if (width <= 0 || available.Count == 0)
            return "";

        var entries = new List<(string Key, string Full, string Compact, string Short)>(Definitions.Length);
        foreach (var def in Definitions)
        {
            if (!available.Contains(def.Command))
                continue;

            if (bindings.GetGesture(def.Command) is not { } gesture)
                continue;

            entries.Add((gesture.Format(), def.Label, def.CompactLabel, def.ShortLabel));
        }

        if (entries.Count == 0)
            return "";

        foreach (var separator in new[] { "   ", "  ", " " })
        {
            var candidate = Join(entries, LabelTier.Full, separator, entries.Count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        foreach (var separator in new[] { "  ", " " })
        {
            var candidate = Join(entries, LabelTier.Compact, separator, entries.Count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        foreach (var separator in new[] { "  ", " " })
        {
            var candidate = Join(entries, LabelTier.Short, separator, entries.Count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        for (var count = entries.Count - 1; count >= 1; count--)
        {
            var candidate = Join(entries, LabelTier.Short, " ", count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        return "";
    }

    private enum LabelTier { Full, Compact, Short }

    private static string Join(
        List<(string Key, string Full, string Compact, string Short)> entries,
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

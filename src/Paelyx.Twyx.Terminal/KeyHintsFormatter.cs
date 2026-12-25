namespace Paelyx.Twyx.Terminal;

internal static class KeyHintsFormatter
{
    private static readonly KeyHintDefinition[] Definitions =
    [
        new(FileCommand.Rename, "Rename", "Ren"),
        new(FileCommand.Copy, "Copy", "Cp"),
        new(FileCommand.Move, "Move", "Mv"),
        new(FileCommand.Recycle, "Recycle", "Rec"),
        new(FileCommand.DeletePermanently, "Delete", "Del"),
        new(FileCommand.NewFile, "New", "New")
    ];

    public static string Format(CommandKeyBindings bindings, IReadOnlySet<FileCommand> available, int width)
    {
        if (width <= 0 || available.Count == 0)
            return "";

        var entries = new List<(string Key, string Label, string ShortLabel)>(Definitions.Length);
        foreach (var def in Definitions)
        {
            if (!available.Contains(def.Command))
                continue;

            if (bindings.GetGesture(def.Command) is not { } gesture)
                continue;

            entries.Add((gesture.Format(), def.Label, def.ShortLabel));
        }

        if (entries.Count == 0)
            return "";

        foreach (var separator in new[] { "   ", "  ", " " })
        {
            var candidate = Join(entries, useShort: false, separator, entries.Count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        foreach (var separator in new[] { "  ", " " })
        {
            var candidate = Join(entries, useShort: true, separator, entries.Count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        for (var count = entries.Count - 1; count >= 1; count--)
        {
            var candidate = Join(entries, useShort: true, " ", count);
            if (TerminalText.MeasureColumns(candidate) <= width)
                return candidate;
        }

        return "";
    }

    private static string Join(
        List<(string Key, string Label, string ShortLabel)> entries,
        bool useShort,
        string separator,
        int count)
    {
        var items = new string[count];
        for (var i = 0; i < count; i++)
        {
            var entry = entries[i];
            items[i] = $"{entry.Key} {(useShort ? entry.ShortLabel : entry.Label)}";
        }

        return " " + string.Join(separator, items);
    }
}

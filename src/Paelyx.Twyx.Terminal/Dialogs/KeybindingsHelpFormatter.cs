using Paelyx.Twyx.Terminal.Input;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal static class KeybindingsHelpFormatter
{
    public static List<string> BuildLines(
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> availableCommands,
        int innerWidth) =>
        BuildEntries(bindings, availableCommands, innerWidth).ConvertAll(static line => line.Text);

    public static List<KeybindingsHelpLine> BuildEntries(
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> availableCommands,
        int innerWidth)
    {
        var width = Math.Max(8, innerWidth);
        var sections = BuildDetailedSections(bindings, availableCommands);
        var lines = new List<KeybindingsHelpLine>();

        if (sections.Count == 0)
        {
            AppendWrapped(lines, "No keyboard shortcuts are currently bound.", width, "empty:0");
            AppendWrapped(lines, "Run 'twyx --reset-keybindings' to restore defaults.", width, "empty:1");
            return lines;
        }

        for (var s = 0; s < sections.Count; s++)
        {
            if (s > 0)
                lines.Add(new KeybindingsHelpLine("", $"sep:{s}", 0));

            var (title, entries) = sections[s];
            AppendWrapped(lines, $"{title}:", width, $"group:{title}");

            var maxKeysWidth = entries.Max(static e => Rendering.TerminalText.MeasureColumns(e.KeysText));
            var columnWidth = Math.Min(maxKeysWidth, Math.Max(10, width / 3));

            foreach (var entry in entries)
            {
                var entryKey = $"action:{entry.Action}|{entry.Description}";
                FormatEntry(lines, entry.KeysText, entry.Description, columnWidth, width, entryKey, entry.Action);
            }
        }

        return lines;
    }

    internal static List<(string GroupTitle, List<(string KeysText, string Description)> Entries)> BuildSections(
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> availableCommands) =>
        BuildDetailedSections(bindings, availableCommands)
            .ConvertAll(static s => (s.GroupTitle, s.Entries.ConvertAll(static e => (e.KeysText, e.Description))));

    private static List<(string GroupTitle, List<(KeyAction Action, string KeysText, string Description)> Entries)> BuildDetailedSections(
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> availableCommands)
    {
        var hasAnyOperation = availableCommands.Any(static c => c != FileCommand.GoToPath);
        var sections = new List<(string, List<(KeyAction, string, string)>)>();

        foreach (var group in KeyActionCatalog.HelpGroups)
        {
            var entries = new List<(KeyAction Action, string KeysText, string Description)>();

            foreach (var descriptor in KeyActionCatalog.All)
            {
                if (descriptor.HelpGroup != group)
                    continue;

                if (descriptor.FileCommand is { } fileCmd)
                {
                    if (fileCmd == FileCommand.CancelOperation)
                    {
                        if (!hasAnyOperation)
                            continue;
                    }
                    else if (!availableCommands.Contains(fileCmd))
                    {
                        continue;
                    }
                }

                AppendActionEntries(entries, bindings, descriptor);
            }

            if (entries.Count > 0)
                sections.Add((KeyActionCatalog.GetHelpGroupDisplayName(group), entries));
        }

        return sections;
    }

    private static void AppendActionEntries(
        List<(KeyAction Action, string KeysText, string Description)> entries,
        CommandKeyBindings bindings,
        KeyActionDescriptor descriptor)
    {
        var applicableContexts = new List<InputContext>();
        var activeByContext = new List<(InputContext Context, string KeysText)>();

        foreach (var leaf in KeyActionCatalog.LeafContexts)
        {
            if (!descriptor.Contexts.HasFlag(leaf))
                continue;

            applicableContexts.Add(leaf);
            var gestures = bindings.GetGestures(leaf, descriptor.Action);
            if (gestures.Count > 0)
                activeByContext.Add((leaf, string.Join(", ", gestures.Select(static g => g.Format()))));
        }

        if (activeByContext.Count == 0)
            return;

        // If every applicable context has the exact same active key list, emit one clean row.
        var firstKeys = activeByContext[0].KeysText;
        if (activeByContext.Count == applicableContexts.Count &&
            activeByContext.All(pair => string.Equals(pair.KeysText, firstKeys, StringComparison.Ordinal)))
        {
            entries.Add((descriptor.Action, firstKeys, descriptor.Description));
            return;
        }

        // Otherwise group contexts that share the same active key list so Help matches dispatch in every context.
        var grouped = new List<(string KeysText, List<string> ContextNames)>();
        foreach (var (context, keysText) in activeByContext)
        {
            var existing = grouped.FindIndex(g => string.Equals(g.KeysText, keysText, StringComparison.Ordinal));
            var name = KeyActionCatalog.GetContextDisplayName(context);
            if (existing >= 0)
                grouped[existing].ContextNames.Add(name);
            else
                grouped.Add((keysText, [name]));
        }

        foreach (var (keysText, contextNames) in grouped)
        {
            var qualifiedDescription = $"{descriptor.Description} ({string.Join(", ", contextNames)})";
            entries.Add((descriptor.Action, keysText, qualifiedDescription));
        }
    }

    private static void AppendWrapped(
        List<KeybindingsHelpLine> lines,
        string text,
        int width,
        string entryKey)
    {
        var wrapped = Rendering.TerminalText.Wrap(text, width);
        for (var i = 0; i < wrapped.Count; i++)
            lines.Add(new KeybindingsHelpLine(wrapped[i], entryKey, i));
    }

    private static void FormatEntry(
        List<KeybindingsHelpLine> lines,
        string keysText,
        string description,
        int columnWidth,
        int maxWidth,
        string entryKey,
        KeyAction action)
    {
        const string indent = "  ";
        const string gap = "  ";
        var keysCols = Rendering.TerminalText.MeasureColumns(keysText);
        var descCols = Rendering.TerminalText.MeasureColumns(description);

        if (keysCols <= columnWidth && indent.Length + columnWidth + gap.Length + descCols <= maxWidth)
        {
            var padding = new string(' ', columnWidth - keysCols);
            lines.Add(new KeybindingsHelpLine($"{indent}{keysText}{padding}{gap}{description}", entryKey, 0, action));
            return;
        }

        var descBudget = maxWidth - indent.Length - columnWidth - gap.Length;
        if (keysCols <= columnWidth && descBudget >= 14)
        {
            var wrappedDesc = Rendering.TerminalText.Wrap(description, descBudget);
            var padding = new string(' ', columnWidth - keysCols);
            lines.Add(new KeybindingsHelpLine($"{indent}{keysText}{padding}{gap}{wrappedDesc[0]}", entryKey, 0, action));
            var continuationIndent = new string(' ', indent.Length + columnWidth + gap.Length);
            for (var i = 1; i < wrappedDesc.Count; i++)
                lines.Add(new KeybindingsHelpLine(continuationIndent + wrappedDesc[i], entryKey, i, action));
            return;
        }

        // Narrow screen or very long shortcut list: put keys on wrapped line(s) followed by indented description.
        var offset = 0;
        var wrappedKeys = Rendering.TerminalText.Wrap(keysText, Math.Max(4, maxWidth - indent.Length));
        foreach (var line in wrappedKeys)
            lines.Add(new KeybindingsHelpLine(indent + line, entryKey, offset++, action));

        var descIndent = "    ";
        var wrappedNarrowDesc = Rendering.TerminalText.Wrap(description, Math.Max(4, maxWidth - descIndent.Length));
        foreach (var line in wrappedNarrowDesc)
            lines.Add(new KeybindingsHelpLine(descIndent + line, entryKey, offset++, action));
    }
}

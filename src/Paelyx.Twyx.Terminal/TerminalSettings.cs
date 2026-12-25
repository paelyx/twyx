namespace Paelyx.Twyx.Terminal;

public sealed record TerminalSettings(
    CommandKeyBindings KeyBindings,
    bool ShowKeyHints = true,
    SettingsWarning? Warning = null)
{
    public static TerminalSettings Default { get; } = new(CommandKeyBindings.Default, ShowKeyHints: true);
}

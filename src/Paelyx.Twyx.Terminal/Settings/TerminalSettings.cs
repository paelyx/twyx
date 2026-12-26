using Paelyx.Twyx.Terminal.Input;

namespace Paelyx.Twyx.Terminal.Settings;

public sealed record TerminalSettings(
    CommandKeyBindings KeyBindings,
    bool ShowKeyHints = true,
    SettingsWarning? Warning = null,
    ColorPalette? Colors = null)
{
    public ColorPalette Colors { get; init; } = Colors ?? ColorPalette.Default;

    public static TerminalSettings Default { get; } = new(
        CommandKeyBindings.Default,
        ShowKeyHints: true,
        Warning: null,
        Colors: ColorPalette.Default);
}

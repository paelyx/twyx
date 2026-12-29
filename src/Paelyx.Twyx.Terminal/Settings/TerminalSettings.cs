using Paelyx.Twyx.Terminal.Input;

namespace Paelyx.Twyx.Terminal.Settings;

public sealed record TerminalSettings(
    CommandKeyBindings KeyBindings,
    bool ShowKeyHints = true,
    SettingsWarning? Warning = null,
    ColorPalette? Colors = null,
    bool TypeToFilter = true)
{
    public ColorPalette Colors { get; init; } = Colors ?? ColorPalette.Default;
}

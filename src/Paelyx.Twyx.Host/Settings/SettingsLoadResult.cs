using Paelyx.Twyx.Terminal.Settings;

namespace Paelyx.Twyx.Host.Settings;

internal sealed record SettingsLoadResult(
    TerminalSettings Settings,
    string? ConfigDirectory,
    string? PathError);

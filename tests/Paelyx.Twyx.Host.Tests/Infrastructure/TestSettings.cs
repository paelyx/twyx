using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;

namespace Paelyx.Twyx.Host.Tests.Infrastructure;

internal static class TestSettings
{
    public static TerminalSettings Default => SettingsLoader.DefaultSettings;
    public static CommandKeyBindings DefaultBindings => SettingsLoader.DefaultSettings.KeyBindings;

    public static TerminalSettings ParseJson(string json, string path = @"C:\cfg\settings.json") =>
        SettingsLoader.Parse(json, path);

    public static CommandKeyBindings WithKeybindings(
        string keybindingsJsonObject,
        out SettingsWarning? warning)
    {
        var parsed = SettingsLoader.Parse(
            $$"""{ "schemaVersion": 1, "keybindings": {{keybindingsJsonObject}} }""",
            @"C:\cfg\settings.json");
        warning = parsed.Warning;
        return parsed.KeyBindings;
    }
}

using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;

namespace Paelyx.Twyx.Host.Tests.Infrastructure;

internal static class TestSettings
{
    private static readonly Lazy<TerminalSettings> EmbeddedDefaults = new(LoadEmbeddedDefaults);

    public static TerminalSettings Default => EmbeddedDefaults.Value;
    public static CommandKeyBindings DefaultBindings => EmbeddedDefaults.Value.KeyBindings;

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

    private static TerminalSettings LoadEmbeddedDefaults()
    {
        var parsed = SettingsParser.ParseEmbedded(EmbeddedSettingsResource.ReadText(), EmbeddedSettingsResource.ResourceName);
        if (parsed.Warning is { } warning)
            throw new InvalidOperationException($"Embedded default settings are invalid: {warning.Reason}");

        return parsed;
    }
}

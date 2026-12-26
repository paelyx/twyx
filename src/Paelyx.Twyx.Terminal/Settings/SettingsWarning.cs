namespace Paelyx.Twyx.Terminal.Settings;

public sealed record SettingsWarning(string Path, string Reason, bool UsedDefaults = true);

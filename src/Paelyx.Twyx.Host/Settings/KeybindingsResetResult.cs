namespace Paelyx.Twyx.Host.Settings;

internal sealed record KeybindingsResetResult(
    bool Succeeded,
    string? SettingsPath,
    string? Stage = null,
    string? Error = null,
    string? Remediation = null);

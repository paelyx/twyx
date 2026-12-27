namespace Paelyx.Twyx.Host.Settings;

internal sealed record SettingsPathEnvironment(
    string BaseDirectory,
    Func<string?> GetConfigDirectoryOverride,
    Func<string?> GetAppDataDirectory,
    Func<string, PortableMarkerCheckResult> CheckPortableMarker)
{
    public static SettingsPathEnvironment Default { get; } = new(
        AppContext.BaseDirectory,
        () => Environment.GetEnvironmentVariable(SettingsPathResolver.ConfigDirEnvironmentVariable),
        () => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        SettingsPathResolver.CheckPortableMarkerOnDisk);

    public static SettingsPathEnvironment ForTest(
        string baseDirectory,
        string? configDirectoryOverride,
        string? appDataDirectory,
        Func<string, PortableMarkerCheckResult>? checkPortableMarker = null) =>
        new(
            baseDirectory,
            () => configDirectoryOverride,
            () => appDataDirectory,
            checkPortableMarker ?? SettingsPathResolver.CheckPortableMarkerOnDisk);
}

namespace Paelyx.Twyx.Host.Settings;

internal static class SettingsPathResolver
{
    public const string ConfigDirEnvironmentVariable = "TWYX_CONFIG_DIR";
    private const string SettingsFileName = "settings.json";

    public static bool TryResolve(string? configDirectoryOverride, out string path, out string? error)
    {
        var configured = configDirectoryOverride ?? Environment.GetEnvironmentVariable(ConfigDirEnvironmentVariable);
        if (!string.IsNullOrEmpty(configured))
        {
            if (!Path.IsPathFullyQualified(configured))
            {
                path = configured;
                error = $"{ConfigDirEnvironmentVariable} must be an absolute path.";
                return false;
            }

            try
            {
                path = Path.Combine(Path.GetFullPath(configured), SettingsFileName);
                error = null;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                path = configured;
                error = $"Invalid {ConfigDirEnvironmentVariable} path.";
                return false;
            }
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            path = SettingsFileName;
            error = "Could not resolve the application data directory.";
            return false;
        }

        path = Path.Combine(appData, "Paelyx", "Twyx", SettingsFileName);
        error = null;
        return true;
    }
}

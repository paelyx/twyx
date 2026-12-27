using System.Globalization;

namespace Paelyx.Twyx.Host.Settings;

internal static class SettingsPathResolver
{
    public const string ConfigDirEnvironmentVariable = "TWYX_CONFIG_DIR";
    public const string PortableMarkerFileName = "portable";
    public const string SettingsFileName = "settings.json";

    public static bool TryResolve(string? configDirectoryOverride, out string path, out string? error)
    {
        var environment = configDirectoryOverride is not null
            ? SettingsPathEnvironment.Default with { GetConfigDirectoryOverride = () => configDirectoryOverride }
            : SettingsPathEnvironment.Default;
        return TryResolve(environment, out path, out error);
    }

    public static bool TryResolve(SettingsPathEnvironment? environment, out string path, out string? error)
    {
        var env = environment ?? SettingsPathEnvironment.Default;

        if (string.IsNullOrWhiteSpace(env.BaseDirectory) || !Path.IsPathFullyQualified(env.BaseDirectory))
        {
            path = env.BaseDirectory ?? SettingsFileName;
            error = "Could not resolve the executable directory for portable mode detection.";
            return false;
        }

        string markerPath;
        string normalizedBaseDir;
        try
        {
            normalizedBaseDir = Path.GetFullPath(env.BaseDirectory);
            markerPath = Path.Combine(normalizedBaseDir, PortableMarkerFileName);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            path = env.BaseDirectory;
            error = "Invalid executable directory path for portable mode detection.";
            return false;
        }

        var markerResult = env.CheckPortableMarker(markerPath);
        if (markerResult.Status == PortableMarkerStatus.Error)
        {
            path = markerPath;
            error = markerResult.Error ?? "Failed to check portable mode marker.";
            return false;
        }

        if (markerResult.Status == PortableMarkerStatus.Present)
        {
            path = Path.Combine(normalizedBaseDir, SettingsFileName);
            error = null;
            return true;
        }

        var configured = env.GetConfigDirectoryOverride();
        if (!string.IsNullOrEmpty(configured))
        {
            if (string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(configured))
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

        var appData = env.GetAppDataDirectory();
        if (string.IsNullOrWhiteSpace(appData) || !Path.IsPathFullyQualified(appData))
        {
            path = SettingsFileName;
            error = "Could not resolve the application data directory.";
            return false;
        }

        try
        {
            path = Path.Combine(Path.GetFullPath(appData), "Paelyx", "Twyx", SettingsFileName);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            path = appData;
            error = "Invalid application data directory path.";
            return false;
        }
    }

    internal static PortableMarkerCheckResult CheckPortableMarkerOnDisk(string markerPath)
    {
        try
        {
            var attributes = File.GetAttributes(markerPath);
            return (attributes & FileAttributes.Directory) == 0
                ? new(PortableMarkerStatus.Present)
                : new(PortableMarkerStatus.Absent);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(PortableMarkerStatus.Absent);
        }
        catch (UnauthorizedAccessException)
        {
            return new(PortableMarkerStatus.Error, "Access denied while checking portable mode marker.");
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or PathTooLongException)
        {
            return new(
                PortableMarkerStatus.Error,
                string.Create(CultureInfo.InvariantCulture, $"Failed to check portable mode marker (error 0x{ex.HResult:X8})."));
        }
    }
}

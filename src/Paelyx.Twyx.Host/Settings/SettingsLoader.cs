using System.Globalization;
using System.Reflection;
using Paelyx.Twyx.Terminal.Settings;

namespace Paelyx.Twyx.Host.Settings;

internal static class SettingsLoader
{
    internal const string ConfigDirEnvironmentVariable = SettingsPathResolver.ConfigDirEnvironmentVariable;
    private const string EmbeddedResourceName = "Paelyx.Twyx.Host.settings.json";

    private static readonly Lazy<TerminalSettings> EmbeddedDefaults = new(LoadEmbeddedDefaults);

    internal static TerminalSettings DefaultSettings => EmbeddedDefaults.Value;

    internal static TerminalSettings Load(string? configDirectoryOverride = null)
    {
        if (!SettingsPathResolver.TryResolve(configDirectoryOverride, out var path, out var pathError))
            return Fallback(path, pathError!);

        if (!TryEnsureSettingsFileExists(path, out var createError))
            return Fallback(path, createError!);

        if (!TryReadSettingsFile(path, out var json, out var readError))
            return Fallback(path, readError!);

        return Parse(json!, path);
    }

    internal static TerminalSettings Parse(string json, string path, TerminalSettings? baseDefaults = null) =>
        SettingsParser.Parse(json, path, baseDefaults ?? EmbeddedDefaults.Value, strictEmbedded: false);

    internal static string ReadEmbeddedDefaults()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedResourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static TerminalSettings LoadEmbeddedDefaults()
    {
        var json = ReadEmbeddedDefaults();
        var parsed = SettingsParser.Parse(json, EmbeddedResourceName, TerminalSettings.Default, strictEmbedded: true);
        if (parsed.Warning is { } warning)
            throw new InvalidOperationException($"Embedded default settings are invalid: {warning.Reason}");

        return parsed;
    }

    private static bool TryEnsureSettingsFileExists(string path, out string? error)
    {
        error = null;
        if (File.Exists(path))
            return true;

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream);
            writer.Write(ReadEmbeddedDefaults());
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another instance created the file concurrently.
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = "Access denied while creating settings file.";
            return false;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            error = FormatEnglishIoReason("create", ex);
            return false;
        }
    }

    private static bool TryReadSettingsFile(string path, out string? json, out string? error)
    {
        try
        {
            json = File.ReadAllText(path);
            error = null;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            json = null;
            error = "Access denied while reading settings file.";
            return false;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            json = null;
            error = FormatEnglishIoReason("read", ex);
            return false;
        }
    }

    private static string FormatEnglishIoReason(string verb, Exception ex) =>
        string.Create(CultureInfo.InvariantCulture, $"Failed to {verb} settings file (error 0x{ex.HResult:X8}).");

    private static TerminalSettings Fallback(string path, string reason) =>
        SettingsParser.Fallback(path, reason, EmbeddedDefaults.Value);
}

using System.Text;
using Paelyx.Twyx.Terminal.Settings;

namespace Paelyx.Twyx.Host.Settings;

internal static class SettingsLoader
{
    internal const string ConfigDirEnvironmentVariable = SettingsPathResolver.ConfigDirEnvironmentVariable;

    private static readonly Lazy<TerminalSettings> EmbeddedDefaults = new(LoadEmbeddedDefaults);

    internal static TerminalSettings DefaultSettings => EmbeddedDefaults.Value;

    internal static TerminalSettings Load(
        string? configDirectoryOverride = null,
        SettingsFileStore? fileStore = null)
    {
        var environment = configDirectoryOverride is not null
            ? SettingsPathEnvironment.Default with { GetConfigDirectoryOverride = () => configDirectoryOverride }
            : SettingsPathEnvironment.Default;
        return Load(environment, fileStore);
    }

    internal static TerminalSettings Load(
        SettingsPathEnvironment environment,
        SettingsFileStore? fileStore = null)
    {
        if (!SettingsPathResolver.TryResolve(environment, out var path, out var pathError))
            return Fallback(path, pathError!);

        var store = fileStore ?? SettingsFileStore.Default;
        if (!store.TryReadBytes(path, out var bytes, out var notFound, out var readError))
        {
            if (!notFound)
                return Fallback(path, readError!);

            if (!store.TryEnsureSettingsFileExists(path, EmbeddedSettingsResource.ReadUtf8Bytes(), out var createError))
                return Fallback(path, createError!);

            if (!store.TryReadBytes(path, out bytes, out var stillNotFound, out readError))
                return Fallback(path, stillNotFound ? "Settings file was not found." : readError!);
        }

        var json = DecodeUtf8(bytes!);
        return Parse(json, path);
    }

    internal static TerminalSettings Parse(string json, string path, TerminalSettings? baseDefaults = null) =>
        SettingsParser.Parse(json, path, baseDefaults ?? EmbeddedDefaults.Value, strictEmbedded: false);

    internal static string ReadEmbeddedDefaults() => EmbeddedSettingsResource.ReadText();

    private static TerminalSettings LoadEmbeddedDefaults()
    {
        var json = EmbeddedSettingsResource.ReadText();
        var parsed = SettingsParser.ParseEmbedded(json, EmbeddedSettingsResource.ResourceName);
        if (parsed.Warning is { } warning)
            throw new InvalidOperationException($"Embedded default settings are invalid: {warning.Reason}");

        return parsed;
    }

    private static string DecodeUtf8(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
            span = span[3..];
        return Encoding.UTF8.GetString(span);
    }

    private static TerminalSettings Fallback(string path, string reason) =>
        SettingsParser.Fallback(path, reason, EmbeddedDefaults.Value);
}

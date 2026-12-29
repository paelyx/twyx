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
        SettingsFileStore? fileStore = null) =>
        LoadWithConfigDirectory(environment, fileStore).Settings;

    internal static SettingsLoadResult LoadWithConfigDirectory(
        string? configDirectoryOverride = null,
        SettingsFileStore? fileStore = null)
    {
        var environment = configDirectoryOverride is not null
            ? SettingsPathEnvironment.Default with { GetConfigDirectoryOverride = () => configDirectoryOverride }
            : SettingsPathEnvironment.Default;
        return LoadWithConfigDirectory(environment, fileStore);
    }

    internal static SettingsLoadResult LoadWithConfigDirectory(
        SettingsPathEnvironment environment,
        SettingsFileStore? fileStore = null)
    {
        if (!SettingsPathResolver.TryResolve(environment, out var path, out var pathError))
            return new(Fallback(path, pathError!), ConfigDirectory: null, PathError: pathError);

        var configDirectory = Path.GetDirectoryName(path);
        var store = fileStore ?? SettingsFileStore.Default;
        if (!store.TryReadBytes(path, out var bytes, out var notFound, out var readError))
        {
            if (!notFound)
                return new(Fallback(path, readError!), configDirectory, PathError: null);

            if (!store.TryEnsureSettingsFileExists(path, EmbeddedSettingsResource.ReadUtf8Bytes(), out var createError))
                return new(Fallback(path, createError!), configDirectory, PathError: null);

            if (!store.TryReadBytes(path, out bytes, out var stillNotFound, out readError))
                return new(Fallback(path, stillNotFound ? "Settings file was not found." : readError!), configDirectory, PathError: null);
        }

        var encoding = SettingsEncoding.DetectBom(bytes);
        try
        {
            var body = bytes.AsSpan(encoding?.Preamble.Length ?? 0);
            return new(Parse((encoding ?? Encoding.UTF8).GetString(body), path), configDirectory, PathError: null);
        }
        catch (DecoderFallbackException)
        {
            return new(Fallback(path, "Invalid Unicode in settings file."), configDirectory, PathError: null);
        }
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

    private static TerminalSettings Fallback(string path, string reason) =>
        SettingsParser.Fallback(path, reason, EmbeddedDefaults.Value);
}

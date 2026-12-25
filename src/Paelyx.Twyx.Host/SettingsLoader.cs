using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Paelyx.Twyx.Terminal;

namespace Paelyx.Twyx.Host;

internal static class SettingsLoader
{
    public const string ConfigDirEnvironmentVariable = "TWYX_CONFIG_DIR";
    private const string EmbeddedResourceName = "Paelyx.Twyx.Host.settings.json";
    private const string SettingsFileName = "settings.json";
    private const int SupportedSchemaVersion = 1;

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false
    };

    private static readonly Lazy<TerminalSettings> EmbeddedDefaults = new(LoadEmbeddedDefaults);

    internal static TerminalSettings DefaultSettings => EmbeddedDefaults.Value;

    public static TerminalSettings Load(string? configDirectoryOverride = null)
    {
        if (!TryResolveSettingsPath(configDirectoryOverride, out var path, out var pathError))
            return Fallback(path, pathError!);

        var defaultJson = ReadEmbeddedDefaults();

        if (!File.Exists(path))
        {
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                using var writer = new StreamWriter(stream);
                writer.Write(defaultJson);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another instance created the file concurrently.
            }
            catch (UnauthorizedAccessException)
            {
                return Fallback(path, "Access denied while creating settings file.");
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
            {
                return Fallback(path, FormatEnglishIoReason("create", ex));
            }
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (UnauthorizedAccessException)
        {
            return Fallback(path, "Access denied while reading settings file.");
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            return Fallback(path, FormatEnglishIoReason("read", ex));
        }

        return Parse(json, path);
    }

    internal static TerminalSettings Parse(string json, string path, TerminalSettings? baseDefaults = null)
    {
        var defaults = baseDefaults ?? EmbeddedDefaults.Value;
        return ParseCore(json, path, defaults, strictEmbedded: false);
    }

    private static TerminalSettings LoadEmbeddedDefaults()
    {
        var json = ReadEmbeddedDefaults();
        var parsed = ParseCore(json, EmbeddedResourceName, TerminalSettings.Default, strictEmbedded: true);
        if (parsed.Warning is { } warning)
            throw new InvalidOperationException($"Embedded default settings are invalid: {warning.Reason}");

        return parsed;
    }

    private static TerminalSettings ParseCore(
        string json,
        string path,
        TerminalSettings defaults,
        bool strictEmbedded)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, ParseOptions);
        }
        catch (JsonException ex)
        {
            var location = ex.LineNumber is long line && ex.BytePositionInLine is long col
                ? string.Create(CultureInfo.InvariantCulture, $" at line {line + 1}, position {col + 1}")
                : "";
            return Fallback(path, $"Invalid JSON syntax{location}.", defaults);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fallback(path, "Settings root must be a JSON object.", defaults);

            int? schemaVersion = null;
            Dictionary<string, string?>? rawKeybindings = null;
            var showKeyHints = defaults.ShowKeyHints;

            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "schemaVersion":
                        if (property.Value.ValueKind != JsonValueKind.Number ||
                            !property.Value.TryGetInt32(out var version))
                            return Fallback(path, "Property 'schemaVersion' must be an integer.", defaults);
                        schemaVersion = version;
                        break;

                    case "keybindings":
                        if (property.Value.ValueKind != JsonValueKind.Object)
                            return Fallback(path, "Property 'keybindings' must be an object.", defaults);

                        rawKeybindings = new Dictionary<string, string?>(StringComparer.Ordinal);
                        foreach (var binding in property.Value.EnumerateObject())
                        {
                            if (binding.Value.ValueKind == JsonValueKind.Null)
                            {
                                rawKeybindings[binding.Name] = null;
                            }
                            else if (binding.Value.ValueKind == JsonValueKind.String)
                            {
                                rawKeybindings[binding.Name] = binding.Value.GetString();
                            }
                            else
                            {
                                return Fallback(path, $"Keybinding '{binding.Name}' must be a string or null.", defaults);
                            }
                        }

                        break;

                    case "ui":
                        if (property.Value.ValueKind != JsonValueKind.Object)
                            return Fallback(path, "Property 'ui' must be an object.", defaults);

                        foreach (var uiProp in property.Value.EnumerateObject())
                        {
                            if (uiProp.Name == "showKeyHints")
                            {
                                if (uiProp.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                                    return Fallback(path, "Property 'ui.showKeyHints' must be a boolean.", defaults);
                                showKeyHints = uiProp.Value.GetBoolean();
                            }
                            else
                            {
                                return Fallback(path, $"Unknown property 'ui.{uiProp.Name}'.", defaults);
                            }
                        }

                        break;

                    default:
                        return Fallback(path, $"Unknown property '{property.Name}'.", defaults);
                }
            }

            if (schemaVersion is null)
                return Fallback(path, "Missing required property 'schemaVersion'.", defaults);

            if (schemaVersion != SupportedSchemaVersion)
            {
                return Fallback(
                    path,
                    string.Create(CultureInfo.InvariantCulture, $"Unsupported schemaVersion {schemaVersion}. Expected {SupportedSchemaVersion}."),
                    defaults);
            }

            CommandKeyBindings? bindings;
            string? bindingsError;
            string? nonFatalWarning = null;
            if (strictEmbedded)
            {
                if (rawKeybindings is null)
                    return Fallback(path, "Missing 'keybindings' in embedded defaults.", defaults);

                if (!CommandKeyBindings.TryBuildStrict(rawKeybindings, out bindings, out bindingsError))
                    return Fallback(path, bindingsError, defaults);
            }
            else
            {
                if (!CommandKeyBindings.TryBuild(rawKeybindings, out bindings, out bindingsError, out nonFatalWarning, defaults.KeyBindings))
                    return Fallback(path, bindingsError, defaults);
            }

            return new TerminalSettings(
                bindings,
                showKeyHints,
                nonFatalWarning is not null ? new SettingsWarning(path, nonFatalWarning, UsedDefaults: false) : null);
        }
    }

    internal static string ReadEmbeddedDefaults()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedResourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static bool TryResolveSettingsPath(string? configDirectoryOverride, out string path, out string? error)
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

    private static string FormatEnglishIoReason(string verb, Exception ex) =>
        string.Create(CultureInfo.InvariantCulture, $"Failed to {verb} settings file (error 0x{ex.HResult:X8}).");

    private static TerminalSettings Fallback(string path, string reason, TerminalSettings? defaults = null) =>
        (defaults ?? EmbeddedDefaults.Value) with { Warning = new SettingsWarning(path, reason) };
}

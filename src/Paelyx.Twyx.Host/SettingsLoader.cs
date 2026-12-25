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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return Fallback(path, $"Failed to create settings file: {ex.Message}");
            }
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return Fallback(path, $"Failed to read settings file: {ex.Message}");
        }

        return Parse(json, path);
    }

    internal static TerminalSettings Parse(string json, string path)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, ParseOptions);
        }
        catch (JsonException ex)
        {
            return Fallback(path, $"Invalid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fallback(path, "Settings root must be a JSON object.");

            int? schemaVersion = null;
            Dictionary<string, string?>? rawKeybindings = null;
            var showKeyHints = TerminalSettings.Default.ShowKeyHints;

            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "schemaVersion":
                        if (property.Value.ValueKind != JsonValueKind.Number ||
                            !property.Value.TryGetInt32(out var version))
                            return Fallback(path, "Property 'schemaVersion' must be an integer.");
                        schemaVersion = version;
                        break;

                    case "keybindings":
                        if (property.Value.ValueKind != JsonValueKind.Object)
                            return Fallback(path, "Property 'keybindings' must be an object.");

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
                                return Fallback(path, $"Keybinding '{binding.Name}' must be a string or null.");
                            }
                        }

                        break;

                    case "ui":
                        if (property.Value.ValueKind != JsonValueKind.Object)
                            return Fallback(path, "Property 'ui' must be an object.");

                        foreach (var uiProp in property.Value.EnumerateObject())
                        {
                            if (uiProp.Name == "showKeyHints")
                            {
                                if (uiProp.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                                    return Fallback(path, "Property 'ui.showKeyHints' must be a boolean.");
                                showKeyHints = uiProp.Value.GetBoolean();
                            }
                            else
                            {
                                return Fallback(path, $"Unknown property 'ui.{uiProp.Name}'.");
                            }
                        }

                        break;

                    default:
                        return Fallback(path, $"Unknown property '{property.Name}'.");
                }
            }

            if (schemaVersion is null)
                return Fallback(path, "Missing required property 'schemaVersion'.");

            if (schemaVersion != SupportedSchemaVersion)
                return Fallback(path, $"Unsupported schemaVersion {schemaVersion}. Expected {SupportedSchemaVersion}.");

            if (!CommandKeyBindings.TryBuild(rawKeybindings, out var bindings, out var bindingsError))
                return Fallback(path, bindingsError);

            return new TerminalSettings(bindings, showKeyHints);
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
                error = $"Invalid {ConfigDirEnvironmentVariable}: {ex.Message}";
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

    private static TerminalSettings Fallback(string path, string reason) =>
        TerminalSettings.Default with { Warning = new SettingsWarning(path, reason) };
}

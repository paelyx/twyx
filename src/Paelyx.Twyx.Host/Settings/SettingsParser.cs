using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;

namespace Paelyx.Twyx.Host.Settings;

internal static class SettingsParser
{
    private const int SupportedSchemaVersion = 1;

    private static readonly JsonDocumentOptions EmbeddedOptions = new() { AllowDuplicateProperties = false };
    private static readonly JsonDocumentOptions UserOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false
    };

    public static TerminalSettings Parse(
        string json,
        string path,
        TerminalSettings defaults,
        bool strictEmbedded)
    {
        Dictionary<string, string?>? rawKeybindings = null;
        var showKeyHints = defaults.ShowKeyHints;
        try
        {
            using var document = JsonDocument.Parse(json, strictEmbedded ? EmbeddedOptions : UserOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fallback(path, "Settings root must be a JSON object.", defaults);

            int? schemaVersion = null;

            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "schemaVersion":
                        if (!TryReadSchemaVersion(property.Value, out var version, out var versionError))
                            return Fallback(path, versionError, defaults);
                        schemaVersion = version;
                        break;

                    case "keybindings":
                        if (!TryReadKeybindings(property.Value, out rawKeybindings, out var bindingsReadError))
                            return Fallback(path, bindingsReadError, defaults);
                        break;

                    case "ui":
                        if (!TryReadUiSettings(property.Value, ref showKeyHints, out var uiError))
                            return Fallback(path, uiError, defaults);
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
        }
        catch (JsonException ex)
        {
            return Fallback(path, FormatJsonSyntaxError(ex), defaults);
        }
        catch (InvalidOperationException) when (!strictEmbedded)
        {
            // Escaped unpaired surrogates can fail either during parsing or lazy string decoding.
            return Fallback(path, "Invalid Unicode in JSON property name or value.", defaults);
        }

        if (!TryBuildKeyBindings(
            rawKeybindings,
            defaults,
            strictEmbedded,
            out var bindings,
            out var bindingsError,
            out var nonFatalWarning))
        {
            return Fallback(path, bindingsError, defaults);
        }

        return new TerminalSettings(
            bindings,
            showKeyHints,
            nonFatalWarning is not null ? new SettingsWarning(path, nonFatalWarning, UsedDefaults: false) : null);
    }

    public static TerminalSettings Fallback(string path, string reason, TerminalSettings defaults) =>
        defaults with { Warning = new SettingsWarning(path, reason) };

    private static bool TryReadSchemaVersion(
        JsonElement value,
        out int version,
        [NotNullWhen(false)] out string? error)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out version))
        {
            version = 0;
            error = "Property 'schemaVersion' must be an integer.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryReadKeybindings(
        JsonElement value,
        [NotNullWhen(true)] out Dictionary<string, string?>? rawKeybindings,
        [NotNullWhen(false)] out string? error)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            rawKeybindings = null;
            error = "Property 'keybindings' must be an object.";
            return false;
        }

        rawKeybindings = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var binding in value.EnumerateObject())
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
                rawKeybindings = null;
                error = $"Keybinding '{binding.Name}' must be a string or null.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryReadUiSettings(
        JsonElement value,
        ref bool showKeyHints,
        [NotNullWhen(false)] out string? error)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            error = "Property 'ui' must be an object.";
            return false;
        }

        foreach (var uiProp in value.EnumerateObject())
        {
            if (uiProp.Name == "showKeyHints")
            {
                if (uiProp.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = "Property 'ui.showKeyHints' must be a boolean.";
                    return false;
                }

                showKeyHints = uiProp.Value.GetBoolean();
            }
            else
            {
                error = $"Unknown property 'ui.{uiProp.Name}'.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryBuildKeyBindings(
        Dictionary<string, string?>? rawKeybindings,
        TerminalSettings defaults,
        bool strictEmbedded,
        [NotNullWhen(true)] out CommandKeyBindings? bindings,
        [NotNullWhen(false)] out string? error,
        out string? nonFatalWarning)
    {
        nonFatalWarning = null;
        if (strictEmbedded)
        {
            if (rawKeybindings is null)
            {
                bindings = null;
                error = "Missing 'keybindings' in embedded defaults.";
                return false;
            }

            return CommandKeyBindings.TryBuildStrict(rawKeybindings, out bindings, out error);
        }

        return CommandKeyBindings.TryBuild(rawKeybindings, out bindings, out error, out nonFatalWarning, defaults.KeyBindings);
    }

    private static string FormatJsonSyntaxError(JsonException ex)
    {
        var location = ex.LineNumber is long line && ex.BytePositionInLine is long col
            ? string.Create(CultureInfo.InvariantCulture, $" at line {line + 1}, position {col + 1}")
            : "";
        return $"Invalid JSON syntax{location}.";
    }
}

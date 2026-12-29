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

    private static readonly string[] RequiredColorKeys =
    [
        "directory",
        "source",
        "configuration",
        "executable",
        "archive",
        "media",
        "default",
        "type",
        "date",
        "size"
    ];

    public static TerminalSettings ParseEmbedded(string json, string path)
    {
        var parsed = ParseInternal(json, path, defaults: null, strictEmbedded: true);
        return parsed;
    }

    public static TerminalSettings Parse(
        string json,
        string path,
        TerminalSettings defaults,
        bool strictEmbedded) =>
        ParseInternal(json, path, defaults, strictEmbedded);

    private static TerminalSettings ParseInternal(
        string json,
        string path,
        TerminalSettings? defaults,
        bool strictEmbedded)
    {
        var fallbackDefaults = defaults ?? new TerminalSettings(CommandKeyBindings.Empty, ShowKeyHints: true, Colors: ColorPalette.Default, TypeToFilter: true);
        var showKeyHints = fallbackDefaults.ShowKeyHints;
        var typeToFilter = fallbackDefaults.TypeToFilter;
        var colors = fallbackDefaults.Colors;
        Dictionary<string, KeybindingOverride>? rawKeybindings = null;
        var hasKeybindings = false;
        var hasUi = false;
        var hasColors = false;
        var keybindingsSectionInvalid = false;
        var warnings = new List<string>();

        try
        {
            using var document = JsonDocument.Parse(json, strictEmbedded ? EmbeddedOptions : UserOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fallback(path, "Settings root must be a JSON object.", fallbackDefaults);

            int? schemaVersion = null;

            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "schemaVersion":
                        if (!TryReadSchemaVersion(property.Value, out var version, out var versionError))
                            return Fallback(path, versionError, fallbackDefaults);
                        schemaVersion = version;
                        break;

                    case "keybindings":
                        hasKeybindings = true;
                        if (!TryReadKeybindingsSection(property.Value, strictEmbedded, out rawKeybindings, out var bindingsError))
                        {
                            if (strictEmbedded)
                                return Fallback(path, bindingsError!, fallbackDefaults);

                            keybindingsSectionInvalid = true;
                            warnings.Add($"{bindingsError} Using default keybindings.");
                        }
                        break;

                    case "ui":
                        hasUi = true;
                        var candidateShowHints = showKeyHints;
                        var candidateTypeToFilter = typeToFilter;
                        if (!TryReadUiSection(property.Value, ref candidateShowHints, ref candidateTypeToFilter, out var uiError))
                        {
                            if (strictEmbedded)
                                return Fallback(path, uiError!, fallbackDefaults);

                            warnings.Add($"{uiError} Using default UI settings.");
                        }
                        else
                        {
                            showKeyHints = candidateShowHints;
                            typeToFilter = candidateTypeToFilter;
                        }
                        break;

                    case "colors":
                        hasColors = true;
                        if (!TryReadColorsSection(property.Value, fallbackDefaults.Colors, strictEmbedded, out var parsedColors, out var colorsError))
                        {
                            if (strictEmbedded)
                                return Fallback(path, colorsError!, fallbackDefaults);

                            warnings.Add($"{colorsError} Using default colors.");
                        }
                        else
                        {
                            colors = parsedColors;
                        }
                        break;

                    default:
                        if (strictEmbedded)
                            return Fallback(path, $"Unknown property '{property.Name}'.", fallbackDefaults);

                        warnings.Add($"Unknown top-level property '{property.Name}' was ignored.");
                        break;
                }
            }

            if (schemaVersion is null)
                return Fallback(path, "Missing required property 'schemaVersion'.", fallbackDefaults);

            if (schemaVersion != SupportedSchemaVersion)
            {
                return Fallback(
                    path,
                    string.Create(CultureInfo.InvariantCulture, $"Unsupported schemaVersion {schemaVersion}. Expected {SupportedSchemaVersion}."),
                    fallbackDefaults);
            }

            if (strictEmbedded)
            {
                if (!hasKeybindings)
                    return Fallback(path, "Missing 'keybindings' in embedded defaults.", fallbackDefaults);
                if (!hasUi)
                    return Fallback(path, "Missing 'ui' in embedded defaults.", fallbackDefaults);
                if (!hasColors)
                    return Fallback(path, "Missing 'colors' in embedded defaults.", fallbackDefaults);
            }
        }
        catch (JsonException ex)
        {
            return Fallback(path, FormatJsonSyntaxError(ex), fallbackDefaults);
        }
        catch (InvalidOperationException) when (!strictEmbedded)
        {
            // Escaped unpaired surrogates can fail either during parsing or lazy string decoding.
            return Fallback(path, "Invalid Unicode in JSON property name or value.", fallbackDefaults);
        }

        CommandKeyBindings bindings;
        if (strictEmbedded)
        {
            if (!CommandKeyBindings.TryBuildStrict(rawKeybindings!, out var strictBindings, out var strictError))
                return Fallback(path, strictError, fallbackDefaults);
            bindings = strictBindings;
        }
        else if (keybindingsSectionInvalid)
        {
            bindings = fallbackDefaults.KeyBindings;
        }
        else
        {
            bindings = CommandKeyBindings.Build(rawKeybindings, fallbackDefaults.KeyBindings, out var bindingWarnings);
            warnings.AddRange(bindingWarnings);
        }

        var warning = warnings.Count > 0
            ? new SettingsWarning(path, string.Join("\n", warnings), UsedDefaults: false)
            : null;

        return new TerminalSettings(bindings, showKeyHints, warning, colors, typeToFilter);
    }

    public static TerminalSettings Fallback(string path, string reason, TerminalSettings defaults) =>
        defaults with { Warning = new SettingsWarning(path, reason, UsedDefaults: true) };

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

    private static bool TryReadKeybindingsSection(
        JsonElement value,
        bool strictEmbedded,
        [NotNullWhen(true)] out Dictionary<string, KeybindingOverride>? rawKeybindings,
        [NotNullWhen(false)] out string? error)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            rawKeybindings = null;
            error = "Property 'keybindings' must be an object.";
            return false;
        }

        rawKeybindings = new Dictionary<string, KeybindingOverride>(StringComparer.Ordinal);
        foreach (var binding in value.EnumerateObject())
        {
            var entry = ParseKeybindingEntry(binding.Name, binding.Value);
            if (strictEmbedded && entry.IsInvalid)
            {
                rawKeybindings = null;
                error = entry.Error ?? $"Invalid keybinding for '{binding.Name}'.";
                return false;
            }

            rawKeybindings[binding.Name] = entry;
        }

        error = null;
        return true;
    }

    private static KeybindingOverride ParseKeybindingEntry(string name, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
            return KeybindingOverride.Disabled;

        if (value.ValueKind == JsonValueKind.String)
        {
            var rawText = value.GetString();
            if (!KeyGesture.TryParse(rawText, out var gesture, out var parseError))
                return KeybindingOverride.Invalid($"Invalid keybinding for '{name}': {parseError} '{name}' was left unbound.");

            return KeybindingOverride.Valid([gesture]);
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var list = new List<KeyGesture>();
            var seen = new HashSet<KeyGesture>();
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    return KeybindingOverride.Invalid($"Keybinding '{name}' array elements must be strings; '{name}' was left unbound.");

                var rawText = item.GetString();
                if (!KeyGesture.TryParse(rawText, out var gesture, out var parseError))
                    return KeybindingOverride.Invalid($"Invalid keybinding in '{name}': {parseError} '{name}' was left unbound.");

                if (!seen.Add(gesture))
                    return KeybindingOverride.Invalid($"Duplicate shortcut '{gesture.Format()}' in '{name}'; '{name}' was left unbound.");

                list.Add(gesture);
            }

            if (list.Count == 0)
                return KeybindingOverride.Invalid($"Keybinding '{name}' must not be an empty array (use null to disable); '{name}' was left unbound.");

            return KeybindingOverride.Valid(list);
        }

        return KeybindingOverride.Invalid($"Keybinding '{name}' must be a string, a non-empty array of strings, or null; '{name}' was left unbound.");
    }

    private static bool TryReadUiSection(
        JsonElement value,
        ref bool showKeyHints,
        ref bool typeToFilter,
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
            else if (uiProp.Name == "typeToFilter")
            {
                if (uiProp.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = "Property 'ui.typeToFilter' must be a boolean.";
                    return false;
                }

                typeToFilter = uiProp.Value.GetBoolean();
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

    private static bool TryReadColorsSection(
        JsonElement value,
        ColorPalette basePalette,
        bool strictEmbedded,
        out ColorPalette palette,
        [NotNullWhen(false)] out string? error)
    {
        palette = basePalette;
        if (value.ValueKind != JsonValueKind.Object)
        {
            error = "Property 'colors' must be an object.";
            return false;
        }

        HashSet<string>? seenKeys = strictEmbedded ? new HashSet<string>(StringComparer.Ordinal) : null;
        foreach (var colorProp in value.EnumerateObject())
        {
            var key = colorProp.Name;
            var text = colorProp.Value.ValueKind == JsonValueKind.String ? colorProp.Value.GetString() : null;
            var valid = RgbColor.TryParse(text, out var parsed);
            var updated = key switch
            {
                "directory" => palette with { Directory = parsed },
                "source" => palette with { Source = parsed },
                "configuration" => palette with { Configuration = parsed },
                "executable" => palette with { Executable = parsed },
                "archive" => palette with { Archive = parsed },
                "media" => palette with { Media = parsed },
                "default" => palette with { DefaultName = parsed },
                "type" => palette with { Type = parsed },
                "date" => palette with { Date = parsed },
                "size" => palette with { Size = parsed },
                _ => null
            };
            if (updated is null)
            {
                error = $"Unknown property 'colors.{key}'.";
                return false;
            }

            if (!valid)
            {
                error = text is null
                    ? $"Property 'colors.{key}' must be a hex RGB string in #RRGGBB format."
                    : $"Invalid color value for 'colors.{key}'. Expected #RRGGBB.";
                return false;
            }

            palette = updated;
            seenKeys?.Add(key);
        }

        if (seenKeys is not null)
        {
            foreach (var requiredKey in RequiredColorKeys)
            {
                if (!seenKeys.Contains(requiredKey))
                {
                    error = $"Missing color '{requiredKey}' in embedded defaults.";
                    return false;
                }
            }
        }

        error = null;
        return true;
    }

    private static string FormatJsonSyntaxError(JsonException ex)
    {
        var location = ex.LineNumber is long line && ex.BytePositionInLine is long col
            ? string.Create(CultureInfo.InvariantCulture, $" at line {line + 1}, position {col + 1}")
            : "";
        return $"Invalid JSON syntax{location}.";
    }
}

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Paelyx.Twyx.Host.Settings;

internal static class KeybindingsResetter
{
    private const int SupportedSchemaVersion = 1;

    private static readonly JsonDocumentOptions UserDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false
    };

    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static KeybindingsResetResult Reset(
        SettingsPathEnvironment? environment = null,
        SettingsFileStore? fileStore = null)
    {
        if (!SettingsPathResolver.TryResolve(environment, out var path, out var pathError))
        {
            return new(
                Succeeded: false,
                SettingsPath: string.IsNullOrWhiteSpace(path) ? null : path,
                Stage: "resolve settings path",
                Error: pathError ?? "Could not resolve the settings file path.",
                Remediation: "Check the 'portable' marker beside the executable, the TWYX_CONFIG_DIR environment variable, or your user profile settings.");
        }

        var store = fileStore ?? SettingsFileStore.Default;
        var defaultBytes = EmbeddedSettingsResource.ReadUtf8Bytes();

        if (!store.TryReadBytes(path, out var originalBytes, out var notFound, out var readError))
        {
            if (notFound)
            {
                if (!store.TryCreateNewAtomically(path, defaultBytes, out var createError))
                {
                    return new(
                        Succeeded: false,
                        SettingsPath: path,
                        Stage: "create settings file",
                        Error: createError ?? "Failed to create settings file.",
                        Remediation: "Verify directory permissions and ensure no other process is creating the file concurrently, then retry 'twyx --reset-keybindings'.");
                }

                return new(Succeeded: true, SettingsPath: Path.GetFullPath(path));
            }

            return new(
                Succeeded: false,
                SettingsPath: path,
                Stage: "read settings file",
                Error: readError ?? "Failed to read settings file.",
                Remediation: "Verify file permissions or close programs locking the file, then retry 'twyx --reset-keybindings'.");
        }

        if (!TryReplaceKeybindingsSection(originalBytes!, defaultBytes, out var updatedBytes, out var parseError))
        {
            return new(
                Succeeded: false,
                SettingsPath: path,
                Stage: "parse settings file",
                Error: parseError,
                Remediation: "Fix the JSON syntax, duplicate properties, or schemaVersion in the settings file, or move/delete the file and re-run 'twyx --reset-keybindings' to recreate defaults.");
        }

        if (updatedBytes.AsSpan().SequenceEqual(originalBytes!))
            return new(Succeeded: true, SettingsPath: Path.GetFullPath(path));

        if (!store.TryReplaceAtomically(path, updatedBytes, out var replaceError))
        {
            return new(
                Succeeded: false,
                SettingsPath: path,
                Stage: "write settings file",
                Error: replaceError ?? "Failed to update settings file.",
                Remediation: "Verify file permissions and disk space, then retry 'twyx --reset-keybindings'.");
        }

        return new(Succeeded: true, SettingsPath: Path.GetFullPath(path));
    }

    internal static bool TryReplaceKeybindingsSection(
        byte[] originalBytes,
        byte[] embeddedDefaultBytes,
        [NotNullWhen(true)] out byte[]? updatedBytes,
        [NotNullWhen(false)] out string? error)
    {
        updatedBytes = null;

        var hasBom = HasUtf8Bom(originalBytes);
        var originalBody = hasBom ? originalBytes[3..] : originalBytes;
        var embeddedBody = HasUtf8Bom(embeddedDefaultBytes) ? embeddedDefaultBytes[3..] : embeddedDefaultBytes;

        if (!TryValidateDocumentForReset(originalBody, out error))
            return false;

        if (!TryExtractRootPropertyValueSpan(embeddedBody, "keybindings", out var embeddedStart, out var embeddedEnd, out _))
        {
            error = "Embedded default settings are missing the 'keybindings' section.";
            return false;
        }

        var embeddedKeybindingsText = Encoding.UTF8.GetString(embeddedBody.AsSpan(embeddedStart, embeddedEnd - embeddedStart));
        var newline = DetectNewline(originalBody);

        byte[] updatedBody;
        if (TryExtractRootPropertyValueSpan(originalBody, "keybindings", out var valueStart, out var valueEnd, out var propStart))
        {
            var indent = DetectLineIndent(originalBody, propStart);
            var formatted = ReindentJsonObject(embeddedKeybindingsText, indent, newline);
            var replacement = Encoding.UTF8.GetBytes(formatted);

            updatedBody = new byte[valueStart + replacement.Length + (originalBody.Length - valueEnd)];
            Buffer.BlockCopy(originalBody, 0, updatedBody, 0, valueStart);
            Buffer.BlockCopy(replacement, 0, updatedBody, valueStart, replacement.Length);
            Buffer.BlockCopy(originalBody, valueEnd, updatedBody, valueStart + replacement.Length, originalBody.Length - valueEnd);
        }
        else
        {
            updatedBody = InsertRootKeybindingsProperty(originalBody, embeddedKeybindingsText, newline);
        }

        if (!TryValidateUpdatedDocument(updatedBody, embeddedBody, out error))
            return false;

        if (hasBom)
        {
            updatedBytes = new byte[3 + updatedBody.Length];
            updatedBytes[0] = 0xEF;
            updatedBytes[1] = 0xBB;
            updatedBytes[2] = 0xBF;
            Buffer.BlockCopy(updatedBody, 0, updatedBytes, 3, updatedBody.Length);
        }
        else
        {
            updatedBytes = updatedBody;
        }

        error = null;
        return true;
    }

    private static bool TryValidateDocumentForReset(byte[] utf8Body, [NotNullWhen(false)] out string? error)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8Body, UserDocumentOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Settings root must be a JSON object.";
                return false;
            }

            if (!root.TryGetProperty("schemaVersion", out var schemaElement))
            {
                error = "Missing required property 'schemaVersion'. Twyx only resets settings files with schemaVersion 1.";
                return false;
            }

            if (schemaElement.ValueKind != JsonValueKind.Number || !schemaElement.TryGetInt32(out var version))
            {
                error = "Property 'schemaVersion' must be an integer.";
                return false;
            }

            if (version != SupportedSchemaVersion)
            {
                error = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Unsupported schemaVersion {version}. Expected {SupportedSchemaVersion}.");
                return false;
            }

            // Force decoding of all property names and string values to catch unpaired surrogates.
            ValidateAllStrings(root);
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            var location = ex.LineNumber is long line && ex.BytePositionInLine is long col
                ? string.Create(CultureInfo.InvariantCulture, $" at line {line + 1}, position {col + 1}")
                : "";
            error = $"Invalid JSON syntax or duplicate property{location}.";
            return false;
        }
        catch (InvalidOperationException)
        {
            error = "Invalid Unicode in JSON property name or value.";
            return false;
        }
    }

    private static void ValidateAllStrings(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    _ = prop.Name;
                    ValidateAllStrings(prop.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    ValidateAllStrings(item);
                break;
            case JsonValueKind.String:
                _ = element.GetString();
                break;
        }
    }

    private static bool TryValidateUpdatedDocument(
        byte[] updatedBody,
        byte[] embeddedBody,
        [NotNullWhen(false)] out string? error)
    {
        try
        {
            using var updatedDoc = JsonDocument.Parse(updatedBody, UserDocumentOptions);
            using var embeddedDoc = JsonDocument.Parse(embeddedBody, UserDocumentOptions);
            if (!updatedDoc.RootElement.TryGetProperty("keybindings", out var updatedKb) ||
                !embeddedDoc.RootElement.TryGetProperty("keybindings", out var embeddedKb) ||
                !JsonElement.DeepEquals(updatedKb, embeddedKb))
            {
                error = "Failed to verify the updated keybindings section before writing.";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            error = "Failed to verify the updated settings JSON before writing.";
            return false;
        }
    }

    private static bool TryExtractRootPropertyValueSpan(
        byte[] utf8Body,
        string propertyName,
        out int valueStart,
        out int valueEnd,
        out int propertyNameStart)
    {
        var reader = new Utf8JsonReader(utf8Body, ReaderOptions);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
            {
                var nameStart = (int)reader.TokenStartIndex;
                var matches = reader.ValueTextEquals(propertyName);
                if (!reader.Read())
                    break;

                var start = (int)reader.TokenStartIndex;
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                    reader.Skip();
                var end = (int)reader.BytesConsumed;

                if (matches)
                {
                    valueStart = start;
                    valueEnd = end;
                    propertyNameStart = nameStart;
                    return true;
                }
            }
        }

        valueStart = 0;
        valueEnd = 0;
        propertyNameStart = 0;
        return false;
    }

    private static byte[] InsertRootKeybindingsProperty(
        byte[] originalBody,
        string embeddedKeybindingsText,
        string newline)
    {
        var reader = new Utf8JsonReader(originalBody, ReaderOptions);
        var firstPropStart = -1;
        var lastValueEnd = -1;
        var rootCloseStart = -1;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
            {
                if (firstPropStart < 0)
                    firstPropStart = (int)reader.TokenStartIndex;

                if (!reader.Read())
                    break;

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                    reader.Skip();

                lastValueEnd = (int)reader.BytesConsumed;
            }
            else if (reader.TokenType == JsonTokenType.EndObject && reader.CurrentDepth == 0)
            {
                rootCloseStart = (int)reader.TokenStartIndex;
                break;
            }
        }

        var indent = firstPropStart >= 0 ? DetectLineIndent(originalBody, firstPropStart) : "    ";
        var formattedObject = ReindentJsonObject(embeddedKeybindingsText, indent, newline);
        var hasTrailingComma = lastValueEnd >= 0 && HasCommaBeforeClose(originalBody, lastValueEnd, rootCloseStart);
        var closeIndent = DetectLineIndent(originalBody, rootCloseStart);

        if (lastValueEnd >= 0 && !hasTrailingComma)
        {
            var tail = Encoding.UTF8.GetString(originalBody, lastValueEnd, rootCloseStart - lastValueEnd);
            var containsComment = tail.Contains("//", StringComparison.Ordinal) || tail.Contains("/*", StringComparison.Ordinal);
            if (!containsComment)
            {
                var cleanInsert = Encoding.UTF8.GetBytes($",{newline}{indent}\"keybindings\": {formattedObject}{newline}{closeIndent}");
                return Splice(originalBody, lastValueEnd, rootCloseStart, cleanInsert);
            }

            var commaBytes = new[] { (byte)',' };
            var propBytes = Encoding.UTF8.GetBytes($"{newline}{indent}\"keybindings\": {formattedObject}{newline}{closeIndent}");
            var withComma = Splice(originalBody, lastValueEnd, lastValueEnd, commaBytes);
            var adjustedClose = rootCloseStart + 1;
            var lineStart = FindLineStart(withComma, adjustedClose);
            var insertAt = IsWhitespaceOnly(withComma, lineStart, adjustedClose) ? lineStart : adjustedClose;
            return Splice(withComma, insertAt, adjustedClose, propBytes);
        }

        var insertPos = FindInsertionBeforeClose(originalBody, lastValueEnd, rootCloseStart);
        var bytesToInsert = Encoding.UTF8.GetBytes($"{newline}{indent}\"keybindings\": {formattedObject}{newline}{closeIndent}");
        return Splice(originalBody, insertPos, rootCloseStart, bytesToInsert);
    }

    private static byte[] Splice(byte[] source, int replaceStart, int replaceEnd, byte[] replacement)
    {
        var result = new byte[replaceStart + replacement.Length + (source.Length - replaceEnd)];
        Buffer.BlockCopy(source, 0, result, 0, replaceStart);
        Buffer.BlockCopy(replacement, 0, result, replaceStart, replacement.Length);
        Buffer.BlockCopy(source, replaceEnd, result, replaceStart + replacement.Length, source.Length - replaceEnd);
        return result;
    }

    private static int FindInsertionBeforeClose(byte[] body, int afterIndex, int rootCloseStart)
    {
        var start = Math.Max(0, afterIndex);
        var pos = rootCloseStart;
        while (pos > start && (body[pos - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            pos--;
        return pos;
    }

    private static bool HasCommaBeforeClose(byte[] body, int start, int end)
    {
        var i = start;
        while (i < end)
        {
            var b = body[i];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                i++;
                continue;
            }

            if (b == (byte)',' )
                return true;

            if (b == (byte)'/' && i + 1 < end)
            {
                if (body[i + 1] == (byte)'/')
                {
                    i += 2;
                    while (i < end && body[i] != (byte)'\n')
                        i++;
                    continue;
                }

                if (body[i + 1] == (byte)'*')
                {
                    i += 2;
                    while (i + 1 < end && !(body[i] == (byte)'*' && body[i + 1] == (byte)'/'))
                        i++;
                    i += 2;
                    continue;
                }
            }

            return false;
        }

        return false;
    }

    private static string DetectNewline(byte[] utf8Body)
    {
        var idx = Array.IndexOf(utf8Body, (byte)'\n');
        return idx > 0 && utf8Body[idx - 1] == (byte)'\r' ? "\r\n" : "\n";
    }

    private static string DetectLineIndent(byte[] utf8Body, int tokenStart)
    {
        var lineStart = FindLineStart(utf8Body, tokenStart);
        var i = lineStart;
        while (i < tokenStart && utf8Body[i] is (byte)' ' or (byte)'\t')
            i++;
        return Encoding.UTF8.GetString(utf8Body, lineStart, i - lineStart);
    }

    private static int FindLineStart(byte[] utf8Body, int index)
    {
        var i = index;
        while (i > 0 && utf8Body[i - 1] != (byte)'\n')
            i--;
        return i;
    }

    private static bool IsWhitespaceOnly(byte[] utf8Body, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (utf8Body[i] is not ((byte)' ' or (byte)'\t'))
                return false;
        }
        return true;
    }

    private static string ReindentJsonObject(string objectText, string targetIndent, string newline)
    {
        var lines = objectText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length == 1)
            return lines[0];

        // Detect base indentation of the closing brace in the embedded JSON object.
        var lastLine = lines[^1];
        var baseIndentLen = 0;
        while (baseIndentLen < lastLine.Length && lastLine[baseIndentLen] is ' ' or '\t')
            baseIndentLen++;

        var sb = new StringBuilder(objectText.Length + lines.Length * 4);
        sb.Append(lines[0]);
        for (var i = 1; i < lines.Length; i++)
        {
            sb.Append(newline);
            var line = lines[i];
            var stripped = line.Length >= baseIndentLen && line.AsSpan(0, baseIndentLen).Trim(" \t").IsEmpty
                ? line[baseIndentLen..]
                : line.TrimStart(' ', '\t');
            sb.Append(targetIndent).Append(stripped);
        }

        return sb.ToString();
    }

    private static bool HasUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
}

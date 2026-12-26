using FluentAssertions;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Host;

public class SettingsLoaderTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("twyx-settings-");

    [Theory]
    [InlineData("/* comment */")]
    [InlineData(",")]
    public void Parse_OnlyUserSettingsAllowCommentsAndTrailingCommas(string extra)
    {
        var json = SettingsLoader.ReadEmbeddedDefaults().TrimEnd()[..^1] + extra + "}";

        SettingsParser.Parse(json, "settings.json", TerminalSettings.Default, strictEmbedded: true)
            .Warning.Should().NotBeNull();
        SettingsLoader.Parse(json, "settings.json").Warning.Should().BeNull();
    }

    [Fact]
    public void Load_CreatesDefaultSettingsOnFirstRunWithoutOverwritingExisting()
    {
        var first = SettingsLoader.Load(_tempDir.FullName);
        first.Warning.Should().BeNull();
        first.ShowKeyHints.Should().BeTrue();
        first.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F5");

        var settingsPath = Path.Combine(_tempDir.FullName, "settings.json");
        File.Exists(settingsPath).Should().BeTrue();

        File.WriteAllText(settingsPath, """
            {
              // User comment
              "schemaVersion": 1,
              "keybindings": {
                "copy": "F9",
                "deletePermanently": null,
              },
              "ui": {
                "showKeyHints": false,
              },
            }
            """);

        var second = SettingsLoader.Load(_tempDir.FullName);
        second.Warning.Should().BeNull();
        second.ShowKeyHints.Should().BeFalse();
        second.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F9");
        second.KeyBindings.GetGesture(FileCommand.DeletePermanently).Should().BeNull();
        second.KeyBindings.GetGesture(FileCommand.Rename)!.Value.Format().Should().Be("F2");
    }

    [Fact]
    public void Parse_MinimalConfigMatchesEmbeddedDefaultsForEveryCommandAndUiOption()
    {
        var minimal = SettingsLoader.Parse("""{ "schemaVersion": 1 }""", @"C:\cfg\settings.json");
        var embedded = SettingsLoader.DefaultSettings;

        minimal.Warning.Should().BeNull();
        minimal.KeyBindings.GetGesture(FileCommand.GoToPath)!.Value.Format().Should().Be("Ctrl+L");
        minimal.ShowKeyHints.Should().Be(embedded.ShowKeyHints);
        minimal.Colors.Should().Be(embedded.Colors);
        foreach (var command in Enum.GetValues<FileCommand>())
            minimal.KeyBindings.GetGesture(command).Should().Be(embedded.KeyBindings.GetGesture(command));
    }

    [Fact]
    public void LegacyBindingOnCtrlL_KeepsOriginalActionAndWarnsWithoutResettingSettings()
    {
        var settings = SettingsLoader.Parse("""
            { "schemaVersion": 1, "keybindings": { "copy": "Ctrl+L" }, "ui": { "showKeyHints": false } }
            """, "settings.json");

        settings.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("Ctrl+L");
        settings.KeyBindings.GetGesture(FileCommand.GoToPath).Should().BeNull();
        settings.Warning!.Reason.Should().ContainAll("Ctrl+L", "goToPath", "copy");
        settings.Warning.UsedDefaults.Should().BeFalse();
        settings.ShowKeyHints.Should().BeFalse();
    }

    [Fact]
    public void DefaultSettings_MatchDocumentedDefaultColorPalette()
    {
        var expected = new ColorPalette(
            Directory: new(0xD6, 0xC9, 0x90),
            Source: new(0xA6, 0xBF, 0xA1),
            Configuration: new(0xA3, 0xBB, 0xD8),
            Executable: new(0xE9, 0xBF, 0x83),
            Archive: new(0xD5, 0x9B, 0x98),
            Media: new(0xBD, 0xA6, 0xD6),
            DefaultName: new(0xE0, 0xE0, 0xE8),
            Type: new(0x92, 0x96, 0xA6),
            Date: new(0xA8, 0xAC, 0xBC),
            Size: new(0xBE, 0xC2, 0xD0));

        ColorPalette.Default.Should().Be(expected);
        SettingsLoader.DefaultSettings.Colors.Should().Be(expected);
    }

    [Fact]
    public void Load_FirstRunWritesColorsAndPartialUserOverridePreservesOtherSettings()
    {
        var first = SettingsLoader.Load(_tempDir.FullName);
        first.Warning.Should().BeNull();
        first.Colors.Should().Be(ColorPalette.Default);

        var settingsPath = Path.Combine(_tempDir.FullName, "settings.json");
        File.ReadAllText(settingsPath).Should().Contain("\"colors\"");

        var emptyColors = SettingsLoader.Parse("""{ "schemaVersion": 1, "colors": {} }""", settingsPath);
        emptyColors.Warning.Should().BeNull();
        emptyColors.Colors.Should().Be(ColorPalette.Default);

        File.WriteAllText(settingsPath, """
            {
              "schemaVersion": 1,
              "keybindings": { "copy": "F9" },
              "ui": { "showKeyHints": false },
              "colors": { "directory": "#80c8FF" }
            }
            """);

        var overridden = SettingsLoader.Load(_tempDir.FullName);
        overridden.Warning.Should().BeNull();
        overridden.ShowKeyHints.Should().BeFalse();
        overridden.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F9");
        overridden.Colors.Should().Be(ColorPalette.Default with { Directory = new(0x80, 0xC8, 0xFF) });
    }

    [Fact]
    public void Parse_AppliesEveryColorOverrideToItsOwnField()
    {
        var parsed = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "colors": {
                "directory": "#010203", "source": "#040506", "configuration": "#070809",
                "executable": "#0A0B0C", "archive": "#0D0E0F", "media": "#101112",
                "default": "#131415", "type": "#161718", "date": "#191A1B", "size": "#1C1D1E"
              }
            }
            """, "settings.json");

        parsed.Warning.Should().BeNull();
        parsed.Colors.Should().Be(new ColorPalette(
            Directory: new(1, 2, 3), Source: new(4, 5, 6), Configuration: new(7, 8, 9),
            Executable: new(10, 11, 12), Archive: new(13, 14, 15), Media: new(16, 17, 18),
            DefaultName: new(19, 20, 21), Type: new(22, 23, 24), Date: new(25, 26, 27), Size: new(28, 29, 30)));
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("source")]
    [InlineData("configuration")]
    [InlineData("executable")]
    [InlineData("archive")]
    [InlineData("media")]
    [InlineData("default")]
    [InlineData("type")]
    [InlineData("date")]
    [InlineData("size")]
    public void Parse_StrictEmbeddedRejectsMissingColorKeyOrColorsSection(string omittedKey)
    {
        var embeddedJson = SettingsLoader.ReadEmbeddedDefaults();
        var missingKeyLine = embeddedJson
            .Split('\n')
            .Where(line => !line.Contains($"\"{omittedKey}\":", StringComparison.Ordinal))
            .ToArray();
        var withoutOneKey = string.Join('\n', missingKeyLine)
            .Replace(",\r\n    }\r\n}", "\r\n    }\r\n}")
            .Replace(",\n    }\n}", "\n    }\n}");

        var missingKeyResult = SettingsParser.Parse(withoutOneKey, "settings.json", TerminalSettings.Default, strictEmbedded: true);
        missingKeyResult.Warning.Should().NotBeNull();
        missingKeyResult.Warning!.UsedDefaults.Should().BeTrue();
        missingKeyResult.Warning.Reason.Should().Contain(omittedKey);

        var withoutSection = """
            {
              "schemaVersion": 1,
              "keybindings": {
                "rename": "F2",
                "copy": "F5",
                "move": "F6",
                "newFolder": "F7",
                "recycle": "Del",
                "deletePermanently": "Shift+Del",
                "newFile": "Alt+N",
                "cancelOperation": "Esc"
              },
              "ui": { "showKeyHints": true }
            }
            """;
        var missingSectionResult = SettingsParser.Parse(withoutSection, "settings.json", TerminalSettings.Default, strictEmbedded: true);
        missingSectionResult.Warning.Should().NotBeNull();
        missingSectionResult.Warning!.UsedDefaults.Should().BeTrue();
        missingSectionResult.Warning.Reason.Should().Contain("colors");
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "colors": null }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": [] }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": null } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": 123 } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": "" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": "80C8FF" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": "#FFF" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": "#80C8FF00" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": "#80C8FG" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": "# 0C8FF" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "folder": "#80C8FF" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "Directory": "#80C8FF" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": "#80C8FF", "directory": "#112233" } }""")]
    [InlineData("""
        {
          "schemaVersion": 1,
          "keybindings": { "copy": "F9" },
          "ui": { "showKeyHints": false },
          "colors": { "directory": "#80C8FF", "source": "#XYZ" }
        }
        """)]
    public void Load_InvalidColorsFallsBackToAllDefaultsWithoutOverwritingFile(string invalidJson)
    {
        var settingsPath = Path.Combine(_tempDir.FullName, "settings.json");
        File.WriteAllText(settingsPath, invalidJson);

        var loaded = SettingsLoader.Load(_tempDir.FullName);

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.Path.Should().Be(settingsPath);
        loaded.Warning.UsedDefaults.Should().BeTrue();
        loaded.Colors.Should().Be(ColorPalette.Default);
        loaded.ShowKeyHints.Should().BeTrue();
        loaded.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F5");
        File.ReadAllText(settingsPath).Should().Be(invalidJson);
    }

    [Fact]
    public void Parse_LegacyConfigWithF7BoundToAnotherCommandPreservesUserBindingAndWarns()
    {
        const string legacyJson = """
            {
              "schemaVersion": 1,
              "keybindings": {
                "copy": "F7"
              }
            }
            """;

        var parsed = SettingsLoader.Parse(legacyJson, @"C:\cfg\settings.json");

        parsed.Warning.Should().NotBeNull();
        parsed.Warning!.UsedDefaults.Should().BeFalse();
        parsed.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F7");
        parsed.KeyBindings.GetGesture(FileCommand.NewFolder).Should().BeNull();

        // Explicit newFolder: null disables without warning
        var disabled = SettingsLoader.Parse("""{ "schemaVersion": 1, "keybindings": { "newFolder": null } }""", @"C:\cfg\settings.json");
        disabled.Warning.Should().BeNull();
        disabled.KeyBindings.GetGesture(FileCommand.NewFolder).Should().BeNull();

        // Explicit newFolder: F8 rebinds cleanly
        var rebound = SettingsLoader.Parse("""{ "schemaVersion": 1, "keybindings": { "newFolder": "F8" } }""", @"C:\cfg\settings.json");
        rebound.Warning.Should().BeNull();
        rebound.KeyBindings.GetGesture(FileCommand.NewFolder)!.Value.Format().Should().Be("F8");
    }

    [Fact]
    public void Load_LegacyRefreshConflictLeavesOnlyConflictingCommandUnbound()
    {
        var path = Path.Combine(_tempDir.FullName, "settings.json");
        const string json = """
            {
              "schemaVersion": 1,
              "keybindings": { "copy": "ctrl+r", "deletePermanently": null, "move": "F9" },
              "ui": { "showKeyHints": false }
            }
            """;
        File.WriteAllText(path, json);

        var loaded = SettingsLoader.Load(_tempDir.FullName);

        loaded.Warning!.UsedDefaults.Should().BeFalse();
        loaded.Warning.Reason.Should().Contain("Ctrl+R").And.Contain("Refresh").And.Contain("copy");
        loaded.KeyBindings.GetGesture(FileCommand.Copy).Should().BeNull();
        loaded.KeyBindings.GetGesture(FileCommand.DeletePermanently).Should().BeNull();
        loaded.KeyBindings.GetGesture(FileCommand.Move)!.Value.Format().Should().Be("F9");
        loaded.ShowKeyHints.Should().BeFalse();
        File.ReadAllText(path).Should().Be(json);
    }

    [Fact]
    public void Load_LegacyNewFileCtrlNMigratesToAltNInMemoryWithoutModifyingFile()
    {
        var path = Path.Combine(_tempDir.FullName, "settings.json");
        const string json = """
            {
              "schemaVersion": 1,
              "keybindings": { "newFile": "Ctrl+N", "deletePermanently": null, "move": "F9" },
              "ui": { "showKeyHints": false }
            }
            """;
        File.WriteAllText(path, json);

        var loaded = SettingsLoader.Load(_tempDir.FullName);

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.UsedDefaults.Should().BeFalse();
        loaded.Warning.Reason.Should().Contain("Ctrl+N").And.Contain("Alt+N").And.Contain("newFile");
        loaded.KeyBindings.GetGesture(FileCommand.NewFile)!.Value.Format().Should().Be("Alt+N");
        loaded.KeyBindings.GetGesture(FileCommand.DeletePermanently).Should().BeNull();
        loaded.KeyBindings.GetGesture(FileCommand.Move)!.Value.Format().Should().Be("F9");
        loaded.ShowKeyHints.Should().BeFalse();
        File.ReadAllText(path).Should().Be(json);
    }

    [Fact]
    public void Load_LegacyReservedCtrlShortcutConflictLeavesOnlyConflictingCommandUnbound()
    {
        var path = Path.Combine(_tempDir.FullName, "settings.json");
        const string json = """
            {
              "schemaVersion": 1,
              "keybindings": { "copy": "ctrl+s", "rename": "ctrl+q", "move": "F9" },
              "ui": { "showKeyHints": false }
            }
            """;
        File.WriteAllText(path, json);

        var loaded = SettingsLoader.Load(_tempDir.FullName);

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.UsedDefaults.Should().BeFalse();
        loaded.Warning.Reason.Should().Contain("Ctrl+S").And.Contain("copy").And.Contain("Ctrl+Q").And.Contain("rename");
        loaded.KeyBindings.GetGesture(FileCommand.Copy).Should().BeNull();
        loaded.KeyBindings.GetGesture(FileCommand.Rename).Should().BeNull();
        loaded.KeyBindings.GetGesture(FileCommand.Move)!.Value.Format().Should().Be("F9");
        loaded.ShowKeyHints.Should().BeFalse();
        File.ReadAllText(path).Should().Be(json);
    }

    [Fact]
    public void Parse_GeneratedSettingsWithCopyBoundToAltNPreservesOtherSettingsAndUnbindsNewFile()
    {
        var json = SettingsLoader.ReadEmbeddedDefaults()
            .Replace("\"copy\": \"F5\"", "\"copy\": \"Alt+N\"")
            .Replace("\"move\": \"F6\"", "\"move\": \"F9\"")
            .Replace("\"deletePermanently\": \"Shift+Del\"", "\"deletePermanently\": null")
            .Replace("\"showKeyHints\": true", "\"showKeyHints\": false");

        var parsed = SettingsLoader.Parse(json, @"C:\cfg\settings.json");

        parsed.Warning.Should().NotBeNull();
        parsed.Warning!.UsedDefaults.Should().BeFalse();
        parsed.Warning.Reason.Should().Contain("Alt+N").And.Contain("copy").And.Contain("newFile");
        parsed.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("Alt+N");
        parsed.KeyBindings.GetGesture(FileCommand.NewFile).Should().BeNull();
        parsed.KeyBindings.GetGesture(FileCommand.Move)!.Value.Format().Should().Be("F9");
        parsed.KeyBindings.GetGesture(FileCommand.DeletePermanently).Should().BeNull();
        parsed.ShowKeyHints.Should().BeFalse();

        // Embedded defaults validation must still reject duplicate Alt+N
        var strict = SettingsParser.Parse(json, "settings.json", TerminalSettings.Default, strictEmbedded: true);
        strict.Warning.Should().NotBeNull();
        strict.Warning!.UsedDefaults.Should().BeTrue();
    }

    [Fact]
    public void Parse_RejectsUnknownPropertiesDuplicatePropertiesWrongSchemaAndInvalidShortcuts()
    {
        var invalidCases = new[]
        {
            """{ "schemaVersion": 2 }""",
            """{ "schemaVersion": 1, "extra": true }""",
            """{ "schemaVersion": 1, "ui": { "showKeyHint": false } }""",
            """{ "schemaVersion": 1, "ui": { "showKeyHints": "yes" } }""",
            """{ "schemaVersion": 1, "keybindings": { "copy": "F9", "copy": "F10" } }""",
            """{ "schemaVersion": 1, "keybindings": { "copy": "" } }""",
            """{ "schemaVersion": 1, "keybindings": { "copy": "F6" } }""",
            """{ "schemaVersion": 1, "keybindings": { "copy": "Tab" } }""",
            """{ "schemaVersion": 1, "keybindings": { "unknown": "F9" } }""",
            """{ not valid json"""
        };

        foreach (var json in invalidCases)
        {
            var settings = SettingsLoader.Parse(json, @"C:\cfg\settings.json");
            settings.Warning.Should().NotBeNull($"Expected error for: {json}");
            settings.Warning!.Path.Should().Be(@"C:\cfg\settings.json");
            settings.ShowKeyHints.Should().BeTrue();
            settings.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F5");
        }
    }

    [Theory]
    [InlineData("{ invalid")]
    [InlineData("""{"schemaVersion":1,"keybindings":{"copy":"\uD800"}}""")]
    [InlineData("""{"schemaVersion":1,"keybindings":{"\uD800":"F9"}}""")]
    public void Load_LeavesCorruptFileUntouchedAndReturnsDefaultWithWarning(string corrupt)
    {
        var settingsPath = Path.Combine(_tempDir.FullName, "settings.json");
        File.WriteAllText(settingsPath, corrupt);

        var loaded = SettingsLoader.Load(_tempDir.FullName);

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.Path.Should().Be(settingsPath);
        loaded.Warning.UsedDefaults.Should().BeTrue();
        loaded.Warning.Reason.Should().StartWith("Invalid");
        loaded.KeyBindings.Should().BeSameAs(SettingsLoader.DefaultSettings.KeyBindings);
        loaded.ShowKeyHints.Should().BeTrue();
        File.ReadAllText(settingsPath).Should().Be(corrupt);
    }

    [Fact]
    public void Load_RejectsRelativeConfigDirOverride()
    {
        var loaded = SettingsLoader.Load("relative\\dir");

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.Reason.Should().Contain(SettingsLoader.ConfigDirEnvironmentVariable);
    }

    public void Dispose()
    {
        if (_tempDir.Exists)
            _tempDir.Delete(recursive: true);
    }
}

using FluentAssertions;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Host;

public class SettingsLoaderTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("twyx-settings-");
    private readonly string _baseDir;
    private readonly string _overrideDir;
    private readonly string _appDataDir;

    public SettingsLoaderTests()
    {
        _baseDir = Path.Combine(_tempDir.FullName, "app");
        _overrideDir = Path.Combine(_tempDir.FullName, "override");
        _appDataDir = Path.Combine(_tempDir.FullName, "appdata");
        Directory.CreateDirectory(_baseDir);
    }

    private SettingsPathEnvironment Env(string? overrideDir = null) =>
        SettingsPathEnvironment.ForTest(_baseDir, overrideDir ?? _overrideDir, _appDataDir);

    [Theory]
    [InlineData("/* comment */")]
    [InlineData(",")]
    public void Parse_OnlyUserSettingsAllowCommentsAndTrailingCommas(string extra)
    {
        var json = EmbeddedSettingsResource.ReadText().TrimEnd()[..^1] + extra + "}";

        SettingsParser.ParseEmbedded(json, "settings.json")
            .Warning.Should().NotBeNull();
        SettingsLoader.Parse(json, "settings.json").Warning.Should().BeNull();
    }

    [Fact]
    public void Load_CreatesDefaultSettingsOnFirstRunWithoutOverwritingExisting()
    {
        var first = SettingsLoader.LoadWithConfigDirectory(Env()).Settings;
        first.Warning.Should().BeNull();
        first.ShowKeyHints.Should().BeTrue();
        first.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F5");
        first.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFile)!.Value.Format().Should().Be("Ctrl+N");
        first.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByName)!.Value.Format().Should().Be("Alt+N");
        first.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ShowKeybindings)!.Value.Format().Should().Be("F1");

        var settingsPath = Path.Combine(_overrideDir, "settings.json");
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

        var second = SettingsLoader.LoadWithConfigDirectory(Env()).Settings;
        second.Warning.Should().BeNull();
        second.ShowKeyHints.Should().BeFalse();
        second.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F9");
        second.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.DeletePermanently).Should().BeNull();
        second.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Rename)!.Value.Format().Should().Be("F2");
    }

    [Fact]
    public void Parse_MinimalConfigMatchesEmbeddedDefaultsForEveryActionAndUiOption()
    {
        var minimal = SettingsLoader.Parse("""{ "schemaVersion": 1 }""", @"C:\cfg\settings.json");
        var embedded = TestSettings.Default;

        minimal.Warning.Should().BeNull();
        minimal.ShowKeyHints.Should().Be(embedded.ShowKeyHints);
        minimal.TypeToFilter.Should().Be(embedded.TypeToFilter);
        minimal.Colors.Should().Be(embedded.Colors);
        foreach (var descriptor in KeyActionCatalog.All)
        {
            foreach (var leaf in KeyActionCatalog.LeafContexts)
            {
                if (!descriptor.Contexts.HasFlag(leaf))
                    continue;
                minimal.KeyBindings.GetGestures(leaf, descriptor.Action)
                    .Should().Equal(embedded.KeyBindings.GetGestures(leaf, descriptor.Action));
            }
        }
    }

    [Fact]
    public void Parse_PlanPartialConfigAppliesOverridesArraysNullsAndInheritedDefaults()
    {
        var parsed = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "showKeybindings": ["F4", "Ctrl+H"],
                "newFile": "Ctrl+N",
                "copy": null,
                "quit": "F10"
              },
              "ui": { "showKeyHints": false }
            }
            """, @"C:\cfg\settings.json");

        parsed.Warning.Should().BeNull();
        parsed.ShowKeyHints.Should().BeFalse();
        parsed.KeyBindings.GetGestures(InputContext.Pane, KeyAction.ShowKeybindings)
            .Select(g => g.Format()).Should().Equal("F4", "Ctrl+H");
        parsed.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFile)!.Value.Format().Should().Be("Ctrl+N");
        parsed.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy).Should().BeNull();
        parsed.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Quit)!.Value.Format().Should().Be("F10");
        parsed.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByName)!.Value.Format().Should().Be("Alt+N");
    }

    [Fact]
    public void Parse_LegacyBindingOnCtrlLAndF7KeepsUserBindingAndWarnsWithoutResettingSettings()
    {
        var ctrlL = SettingsLoader.Parse("""
            { "schemaVersion": 1, "keybindings": { "copy": "Ctrl+L" }, "ui": { "showKeyHints": false } }
            """, "settings.json");

        ctrlL.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("Ctrl+L");
        ctrlL.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.GoToPath).Should().BeNull();
        ctrlL.Warning!.Reason.Should().ContainAll("Ctrl+L", "goToPath", "copy", "--reset-keybindings");
        ctrlL.Warning.UsedDefaults.Should().BeFalse();
        ctrlL.ShowKeyHints.Should().BeFalse();

        var f7 = SettingsLoader.Parse("""
            { "schemaVersion": 1, "keybindings": { "copy": "F7" } }
            """, "settings.json");
        f7.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F7");
        f7.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFolder).Should().BeNull();
        f7.Warning!.UsedDefaults.Should().BeFalse();
        f7.Warning.Reason.Should().ContainAll("F7", "copy", "newFolder");
    }

    [Fact]
    public void Parse_LegacyNewFileAltNPreservesNewFileAndWarnsAboutUnboundSortByName()
    {
        var parsed = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": { "newFile": "Alt+N" },
              "ui": { "showKeyHints": false }
            }
            """, "settings.json");

        parsed.Warning.Should().NotBeNull();
        parsed.Warning!.UsedDefaults.Should().BeFalse();
        parsed.Warning.Reason.Should().ContainAll("Pane", "Alt+N", "newFile", "sortByName", "--reset-keybindings");
        parsed.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFile)!.Value.Format().Should().Be("Alt+N");
        parsed.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByName).Should().BeNull();
        parsed.ShowKeyHints.Should().BeFalse();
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
            Media: new(0xDD, 0xAF, 0xA6),
            DefaultName: new(0xE0, 0xDD, 0xD5),
            Type: new(0x9A, 0x94, 0x8C),
            Date: new(0xB0, 0xAB, 0xA2),
            Size: new(0xC6, 0xC1, 0xB8));

        ColorPalette.Default.Should().Be(expected);
        TestSettings.Default.Colors.Should().Be(expected);
    }

    [Fact]
    public void Load_FirstRunWritesColorsAndPartialUserOverridePreservesOtherSettings()
    {
        var first = SettingsLoader.LoadWithConfigDirectory(Env()).Settings;
        first.Warning.Should().BeNull();
        first.Colors.Should().Be(ColorPalette.Default);

        var settingsPath = Path.Combine(_overrideDir, "settings.json");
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

        var overridden = SettingsLoader.LoadWithConfigDirectory(Env()).Settings;
        overridden.Warning.Should().BeNull();
        overridden.ShowKeyHints.Should().BeFalse();
        overridden.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F9");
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
    public void Parse_StrictEmbeddedRejectsMissingColorKeyOrMissingAction(string omittedColorKey)
    {
        var embeddedJson = EmbeddedSettingsResource.ReadText();
        var missingKeyLine = embeddedJson
            .Split('\n')
            .Where(line => !line.Contains($"\"{omittedColorKey}\":", StringComparison.Ordinal))
            .ToArray();
        var withoutOneKey = string.Join('\n', missingKeyLine)
            .Replace(",\r\n    }\r\n}", "\r\n    }\r\n}")
            .Replace(",\n    }\n}", "\n    }\n}");

        var missingKeyResult = SettingsParser.ParseEmbedded(withoutOneKey, "settings.json");
        missingKeyResult.Warning.Should().NotBeNull();
        missingKeyResult.Warning!.UsedDefaults.Should().BeTrue();
        missingKeyResult.Warning.Reason.Should().Contain(omittedColorKey);
    }

    [Fact]
    public void Parse_StrictEmbeddedRejectsMissingKeybindingActionOrNullValue()
    {
        var embeddedJson = EmbeddedSettingsResource.ReadText();
        var missingAction = string.Join('\n', embeddedJson.Split('\n').Where(l => !l.Contains("\"showKeybindings\":", StringComparison.Ordinal)));
        var missingResult = SettingsParser.ParseEmbedded(missingAction, "settings.json");
        missingResult.Warning.Should().NotBeNull();
        missingResult.Warning!.Reason.Should().Contain("showKeybindings");

        var nullAction = embeddedJson.Replace("\"showKeybindings\": \"F1\"", "\"showKeybindings\": null");
        var nullResult = SettingsParser.ParseEmbedded(nullAction, "settings.json");
        nullResult.Warning.Should().NotBeNull();
        nullResult.Warning!.Reason.Should().Contain("showKeybindings");
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "keybindings": { "copy": "F9" }, "ui": { "showKeyHints": false }, "colors": null }""")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": { "copy": "F9" }, "ui": { "showKeyHints": false }, "colors": [] }""")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": { "copy": "F9" }, "ui": { "showKeyHints": false }, "colors": { "directory": null } }""")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": { "copy": "F9" }, "ui": { "showKeyHints": false }, "colors": { "directory": "#XYZ" } }""")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": { "copy": "F9" }, "ui": { "showKeyHints": false }, "colors": { "folder": "#80C8FF" } }""")]
    public void Load_InvalidColorsFallsBackOnlyColorsAndPreservesValidKeybindingsAndUi(string json)
    {
        Directory.CreateDirectory(_overrideDir);
        var settingsPath = Path.Combine(_overrideDir, "settings.json");
        File.WriteAllText(settingsPath, json);

        var loaded = SettingsLoader.LoadWithConfigDirectory(Env()).Settings;

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.Path.Should().Be(settingsPath);
        loaded.Warning.UsedDefaults.Should().BeFalse();
        loaded.Colors.Should().Be(ColorPalette.Default);
        loaded.ShowKeyHints.Should().BeFalse();
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F9");
        File.ReadAllText(settingsPath).Should().Be(json);
    }

    [Fact]
    public void Parse_PreservesUnknownTopLevelPropertiesAndIndependentValidSectionsWithWarning()
    {
        var parsed = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "futureFeature": { "enabled": true },
              "keybindings": { "copy": "F9" },
              "ui": { "showKeyHints": "invalid" },
              "colors": { "directory": "#80C8FF" }
            }
            """, @"C:\cfg\settings.json");

        parsed.Warning.Should().NotBeNull();
        parsed.Warning!.UsedDefaults.Should().BeFalse();
        parsed.Warning.Reason.Should().Contain("futureFeature").And.Contain("ui.showKeyHints");
        parsed.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F9");
        parsed.Colors.Directory.Should().Be(new RgbColor(0x80, 0xC8, 0xFF));
        parsed.ShowKeyHints.Should().BeTrue(); // ui section fell back independently
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 2 }""")]
    [InlineData("""{ "keybindings": { "copy": "F9" } }""")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": { "copy": "F9", "copy": "F10" } }""")]
    [InlineData("""{ "schemaVersion": 1, "colors": { "directory": "#80C8FF", "directory": "#112233" } }""")]
    [InlineData("""{ not valid json""")]
    [InlineData("""{"schemaVersion":1,"keybindings":{"copy":"\uD800"}}""")]
    [InlineData("""{"schemaVersion":1,"keybindings":{"\uD800":"F9"}}""")]
    [InlineData("""[]""")]
    public void Load_FatalDocumentErrorFallsBackToAllDefaultsAndLeavesFileUntouched(string corrupt)
    {
        Directory.CreateDirectory(_overrideDir);
        var settingsPath = Path.Combine(_overrideDir, "settings.json");
        File.WriteAllText(settingsPath, corrupt);

        var loaded = SettingsLoader.LoadWithConfigDirectory(Env()).Settings;

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.Path.Should().Be(settingsPath);
        loaded.Warning.UsedDefaults.Should().BeTrue();
        foreach (var descriptor in KeyActionCatalog.All)
        {
            foreach (var leaf in KeyActionCatalog.LeafContexts)
            {
                if (!descriptor.Contexts.HasFlag(leaf))
                    continue;

                loaded.KeyBindings.GetGestures(leaf, descriptor.Action)
                    .Should().Equal(TestSettings.Default.KeyBindings.GetGestures(leaf, descriptor.Action));
            }
        }
        loaded.ShowKeyHints.Should().BeTrue();
        loaded.Colors.Should().Be(ColorPalette.Default);
        File.ReadAllText(settingsPath).Should().Be(corrupt);
    }

    [Fact]
    public void Load_RejectsRelativeConfigDirOverride()
    {
        var loaded = SettingsLoader.LoadWithConfigDirectory(Env("relative\\dir")).Settings;

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.UsedDefaults.Should().BeTrue();
        loaded.Warning.Reason.Should().Contain(SettingsPathResolver.ConfigDirEnvironmentVariable);
    }

    [Fact]
    public void Parse_SupportsTypeToFilterSettingAndValidatesTypeIndependently()
    {
        var disabled = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "ui": { "typeToFilter": false }
            }
            """, @"C:\cfg\settings.json");
        disabled.Warning.Should().BeNull();
        disabled.TypeToFilter.Should().BeFalse();
        disabled.ShowKeyHints.Should().BeTrue();

        var inherited = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "ui": { "showKeyHints": false }
            }
            """, @"C:\cfg\settings.json");
        inherited.Warning.Should().BeNull();
        inherited.TypeToFilter.Should().BeTrue();
        inherited.ShowKeyHints.Should().BeFalse();

        var invalid = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": { "copy": "F9" },
              "ui": { "typeToFilter": "yes" },
              "colors": { "directory": "#80C8FF" }
            }
            """, @"C:\cfg\settings.json");
        invalid.Warning.Should().NotBeNull();
        invalid.Warning!.UsedDefaults.Should().BeFalse();
        invalid.Warning.Reason.Should().Contain("ui.typeToFilter");
        invalid.TypeToFilter.Should().BeTrue();
        invalid.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F9");
        invalid.Colors.Directory.Should().Be(new RgbColor(0x80, 0xC8, 0xFF));
    }

    public void Dispose()
    {
        if (_tempDir.Exists)
            _tempDir.Delete(recursive: true);
    }
}

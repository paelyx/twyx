using FluentAssertions;
using Paelyx.Twyx.Host;
using Paelyx.Twyx.Terminal;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

public class SettingsLoaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"twyx-settings-{Guid.NewGuid():N}");

    [Fact]
    public void Load_CreatesDefaultSettingsOnFirstRunWithoutOverwritingExisting()
    {
        var first = SettingsLoader.Load(_tempDir);
        first.Warning.Should().BeNull();
        first.ShowKeyHints.Should().BeTrue();
        first.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F5");

        var settingsPath = Path.Combine(_tempDir, "settings.json");
        File.Exists(settingsPath).Should().BeTrue();

        // Modify user file and reload -> user edits are preserved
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

        var second = SettingsLoader.Load(_tempDir);
        second.Warning.Should().BeNull();
        second.ShowKeyHints.Should().BeFalse();
        second.KeyBindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F9");
        second.KeyBindings.GetGesture(FileCommand.DeletePermanently).Should().BeNull();
        second.KeyBindings.GetGesture(FileCommand.Rename)!.Value.Format().Should().Be("F2");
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
            """{ "schemaVersion": 1, "keybindings": { "copy": "Q" } }""",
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

    [Fact]
    public void Load_LeavesCorruptFileUntouchedAndReturnsDefaultWithWarning()
    {
        Directory.CreateDirectory(_tempDir);
        var settingsPath = Path.Combine(_tempDir, "settings.json");
        const string corrupt = "{ invalid";
        File.WriteAllText(settingsPath, corrupt);

        var loaded = SettingsLoader.Load(_tempDir);

        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.Path.Should().Be(settingsPath);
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
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}

using System.Text.Json;
using FluentAssertions;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Terminal.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Host;

public class PortableGuideTests
{
    [Fact]
    public void Guide_TablesMatchAllShippedDefaultsAndCatalogActions()
    {
        using var settings = JsonDocument.Parse(SettingsLoader.ReadEmbeddedDefaults());
        var root = settings.RootElement;
        var bindings = root.GetProperty("keybindings");
        bindings.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(KeyActionCatalog.All.Select(action => action.Id));

        var expected = new List<string>();
        foreach (var binding in bindings.EnumerateObject())
        {
            if (KeyActionCatalog.TryGetById(binding.Name, out var descriptor) && descriptor.DriveLetter is { } letter)
            {
                binding.Name.Should().Be($"drive{letter}");
                binding.Value.GetString().Should().Be(letter.ToString());
                continue;
            }

            var keys = binding.Value.ValueKind == JsonValueKind.Array
                ? string.Join(", ", binding.Value.EnumerateArray().Select(key => $"`{key.GetString()}`"))
                : $"`{binding.Value.GetString()}`";
            expected.Add($"| {keys} | `{binding.Name}` |");
        }
        expected.Add("| `A`–`Z` | `driveA`–`driveZ` |");
        foreach (var option in root.GetProperty("ui").EnumerateObject())
            expected.Add($"| `ui.{option.Name}` | `{option.Value.GetRawText()}` |");
        foreach (var color in root.GetProperty("colors").EnumerateObject())
            expected.Add($"| `{color.Name}` | `{color.Value.GetString()}` |");

        var rows = ReadGuide().Split('\n')
            .Where(line => line.StartsWith("| `", StringComparison.Ordinal))
            .Select(line => line.Split('|'))
            .Select(cells => $"|{cells[1]}|{cells[2]}|");
        rows.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void Guide_ExampleLoadsWithoutWarningsAndKeepsBothShortcuts()
    {
        var example = ReadGuide().Split("```json", StringSplitOptions.None)[1].Split("```", StringSplitOptions.None)[0];

        var settings = SettingsLoader.Parse(example, "Guide example");

        settings.Warning.Should().BeNull();
        settings.Colors.Directory.ToHex().Should().Be("#80C8FF");
        settings.KeyBindings.GetGestures(InputContext.Pane, KeyAction.ToggleMarkAndAdvance)
            .Select(key => key.Format()).Should().Equal("Shift+Down", "Ins");
    }

    private static string ReadGuide()
    {
        using var reader = new StreamReader(typeof(PortableGuideTests).Assembly.GetManifestResourceStream("PortableGuide")!);
        return reader.ReadToEnd();
    }
}

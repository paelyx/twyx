using FluentAssertions;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Input;

public class KeyHintsFormatterTests
{
    private static readonly HashSet<FileCommand> AllBarCommands =
    [
        FileCommand.Rename,
        FileCommand.Copy,
        FileCommand.Move,
        FileCommand.NewFolder,
        FileCommand.Recycle,
        FileCommand.DeletePermanently,
        FileCommand.NewFile,
        FileCommand.GoToPath
    ];

    [Fact]
    public void Format_ShowsHelpAndSortOnWideWindowAndPrioritizesOperationsOn80Columns()
    {
        var wide = KeyHintsFormatter.Format(TestSettings.DefaultBindings, AllBarCommands, 200);
        wide.Should().Contain("Ctrl+N New file");
        wide.Should().Contain("Space Mark");
        wide.Should().Contain("F1 Help");
        wide.Should().Contain("Alt+N Sort name");
        wide.Should().Contain("Alt+T Sort type");
        wide.Should().Contain("Alt+D Sort date");
        wide.Should().Contain("Alt+S Sort size");
        TerminalText.MeasureColumns(wide).Should().BeLessThanOrEqualTo(200);

        var compact80 = KeyHintsFormatter.Format(TestSettings.DefaultBindings, AllBarCommands, 80);
        compact80.Should().Be(" F2 Ren F5 Cp F6 Mv F7 Folder Del Rec Shift+Del Del Ctrl+N File Ctrl+L Path");
        TerminalText.MeasureColumns(compact80).Should().BeLessThanOrEqualTo(80);
    }

    [Theory]
    [InlineData("\"F9\"", " F9 Go to path   Space Mark   F1 Help   Alt+N Sort name   Alt+T Sort type   Alt+D Sort date   Alt+S Sort size")]
    [InlineData("null", " Space Mark   F1 Help   Alt+N Sort name   Alt+T Sort type   Alt+D Sort date   Alt+S Sort size")]
    public void GoToPath_BindingControlsBothKeyHandlingAndHint(string jsonValue, string expected)
    {
        var bindings = TestSettings.WithKeybindings($$"""{ "goToPath": {{jsonValue}} }""", out var warning);
        warning.Should().BeNull();
        var available = new HashSet<FileCommand> { FileCommand.GoToPath };

        KeyHintsFormatter.Format(bindings, available, 120).Should().Be(expected);
        bindings.TryGetCommand(new Key(KeyCode.L | KeyCode.CtrlMask), out _).Should().BeFalse();
        var hasF9 = bindings.TryGetCommand(new Key(KeyCode.F9), out var cmd);
        hasF9.Should().Be(jsonValue != "null");
        if (hasF9)
            cmd.Should().Be(FileCommand.GoToPath);
    }

    [Fact]
    public void Format_ReflectsCustomBindingsAndOmitsDisabledOrUnavailableCommands()
    {
        var bindings = TestSettings.WithKeybindings("""
            {
              "copy": "F9",
              "newFolder": "F8",
              "deletePermanently": null,
              "toggleMark": null,
              "showKeybindings": null,
              "sortByName": null,
              "sortByType": null,
              "sortByDate": null,
              "sortBySize": null
            }
            """, out var warning);
        warning.Should().BeNull();

        var available = new HashSet<FileCommand>
        {
            FileCommand.Rename,
            FileCommand.Copy,
            FileCommand.NewFolder,
            FileCommand.DeletePermanently
        };
        var line = KeyHintsFormatter.Format(bindings, available, 80);

        line.Should().Be(" F2 Rename   F9 Copy   F8 New folder");
    }

    [Fact]
    public void Format_DriveSelectorContextUsesResolvedDriveSelectorBindingsAndOmitsDisabled()
    {
        var defaultLine = KeyHintsFormatter.Format(TestSettings.DefaultBindings, AllBarCommands, 120, InputContext.DriveSelector);
        defaultLine.Should().Contain("Left/Right Select drive")
            .And.Contain("Enter Open")
            .And.Contain("A-Z Jump")
            .And.Contain("Esc Cancel")
            .And.Contain("F1 Help");

        var custom = TestSettings.WithKeybindings("""
            {
              "driveConfirm": "F10",
              "driveCancel": null,
              "showKeybindings": "F4"
            }
            """, out var warning);
        warning.Should().BeNull();

        var customLine = KeyHintsFormatter.Format(custom, AllBarCommands, 120, InputContext.DriveSelector);
        customLine.Should().Contain("F10 Open")
            .And.Contain("F4 Help")
            .And.NotContain("Cancel")
            .And.NotContain("Esc");
    }

    [Fact]
    public void Format_DriveSelectorJumpHintReflectsPartialDisableAndRemappingHonestly()
    {
        var partialDisabled = TestSettings.WithKeybindings("""
            {
              "driveC": null
            }
            """, out var warn1);
        warn1.Should().BeNull();
        var partialLine = KeyHintsFormatter.Format(partialDisabled, AllBarCommands, 120, InputContext.DriveSelector);
        partialLine.Should().NotContain("A-Z Jump").And.Contain("A-B,D-Z Jump");

        var disabledAndRemapped = TestSettings.WithKeybindings("""
            {
              "driveC": null,
              "driveD": "F8"
            }
            """, out var warn2);
        warn2.Should().BeNull();
        var remappedLine = KeyHintsFormatter.Format(disabledAndRemapped, AllBarCommands, 120, InputContext.DriveSelector);
        remappedLine.Should().NotContain("A-Z Jump").And.Contain("A-B,E-Z,F8 Jump");

        // All drive letters disabled except driveD -> F8
        var onlyOneRemappedEntries = Enumerable.Range(0, 26)
            .Select(i => (char)('A' + i))
            .Select(ch => ch == 'D' ? "\"driveD\": \"F8\"" : $"\"drive{ch}\": null");
        var onlyOneRemapped = TestSettings.WithKeybindings("{" + string.Join(',', onlyOneRemappedEntries) + "}", out var warn3);
        warn3.Should().BeNull();
        var singleLine = KeyHintsFormatter.Format(onlyOneRemapped, AllBarCommands, 120, InputContext.DriveSelector);
        singleLine.Should().NotContain("A-Z Jump").And.Contain("F8 Jump");

        // All 26 drive letters disabled -> Jump hint omitted
        var allDisabledEntries = Enumerable.Range(0, 26)
            .Select(i => $"\"drive{(char)('A' + i)}\": null");
        var allDisabled = TestSettings.WithKeybindings("{" + string.Join(',', allDisabledEntries) + "}", out var warn4);
        warn4.Should().BeNull();
        var disabledLine = KeyHintsFormatter.Format(allDisabled, AllBarCommands, 120, InputContext.DriveSelector);
        disabledLine.Should().NotContain("Jump");
    }

    [Fact]
    public void Format_ShortensLabelsThenDropsWholeHintsWithoutCuttingModifiers()
    {
        var narrow = KeyHintsFormatter.Format(TestSettings.DefaultBindings, AllBarCommands, 64);
        TerminalText.MeasureColumns(narrow).Should().BeLessThanOrEqualTo(64);
        narrow.Should().Contain("Shift+Del");

        var veryNarrow = KeyHintsFormatter.Format(TestSettings.DefaultBindings, AllBarCommands, 25);
        TerminalText.MeasureColumns(veryNarrow).Should().BeLessThanOrEqualTo(25);
        veryNarrow.Should().NotContain("Shift+");
        veryNarrow.Should().StartWith(" F2 ");
    }
}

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

    private static string Format(
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> available,
        int width,
        InputContext context = InputContext.Pane) =>
        string.Concat(KeyHintsFormatter.Format(bindings, available, width, context)
            .Select(hint => $"{new string(' ', hint.Gap)}{hint.Key} {hint.Label}"));

    [Fact]
    public void Format_ShowsHelpMarkAndSortOnWideWindowAndPrioritizesOperationsOn80Columns()
    {
        var fullWide = Format(TestSettings.DefaultBindings, AllBarCommands, 440);
        fullWide.Should().Contain("Ctrl+N New file");
        fullWide.Should().Contain("Space Mark");
        fullWide.Should().Contain("F1 Help");
        fullWide.Should().Contain("Shift+Down Mark down");
        fullWide.Should().Contain("Shift+Up Mark up");
        fullWide.Should().Contain("Alt+N Sort name");
        fullWide.Should().Contain("Alt+T Sort type");
        fullWide.Should().Contain("Alt+D Sort date");
        fullWide.Should().Contain("Alt+S Sort size");
        fullWide.Should().Contain("Alt+P Pin tab");
        fullWide.Should().Contain("Ctrl+Alt+Left Prev tab");
        fullWide.Should().Contain("Ctrl+Alt+Right Next tab");
        fullWide.Should().Contain("Alt+Home Tab home");
        fullWide.Should().Contain("Alt+W Close tab");
        fullWide.Should().Contain("Ctrl+Right Open right");
        fullWide.Should().Contain("Ctrl+Left Open left");
        fullWide.Should().Contain("Alt+[ Back");
        fullWide.Should().Contain("Alt+] Forward");
        TerminalText.MeasureColumns(fullWide).Should().BeLessThanOrEqualTo(440);

        var medium = Format(TestSettings.DefaultBindings, AllBarCommands, 360);
        medium.Should().Contain("Ctrl+N File");
        medium.Should().Contain("Space Mark");
        medium.Should().Contain("F1 Help");
        medium.Should().Contain("Shift+Down Mark↓");
        medium.Should().Contain("Shift+Up Mark↑");
        medium.Should().Contain("Alt+N Name");
        medium.Should().Contain("Ctrl+Right →Pane");
        medium.Should().Contain("Ctrl+Left ←Pane");
        medium.Should().Contain("Alt+[ Back");
        medium.Should().Contain("Alt+] Fwd");
        TerminalText.MeasureColumns(medium).Should().BeLessThanOrEqualTo(360);

        var compact80 = Format(TestSettings.DefaultBindings, AllBarCommands, 80);
        compact80.Should().Be(" F2 Ren F5 Cp F6 Mv F7 Folder Del Rec Shift+Del Del Ctrl+N File Ctrl+L Path");
        TerminalText.MeasureColumns(compact80).Should().BeLessThanOrEqualTo(80);
    }

    [Theory]
    [InlineData("\"F9\"", " F9 Go to path   Space Mark   F1 Help   Shift+Down Mark down   Shift+Up Mark up   Alt+N Sort name   Alt+T Sort type   Alt+D Sort date   Alt+S Sort size   Alt+P Pin tab   Ctrl+Alt+Left Prev tab   Ctrl+Alt+Right Next tab   Alt+Home Tab home   Alt+W Close tab   Ctrl+Right Open right   Ctrl+Left Open left   Alt+[ Back   Alt+] Forward")]
    [InlineData("null", " Space Mark   F1 Help   Shift+Down Mark down   Shift+Up Mark up   Alt+N Sort name   Alt+T Sort type   Alt+D Sort date   Alt+S Sort size   Alt+P Pin tab   Ctrl+Alt+Left Prev tab   Ctrl+Alt+Right Next tab   Alt+Home Tab home   Alt+W Close tab   Ctrl+Right Open right   Ctrl+Left Open left   Alt+[ Back   Alt+] Forward")]
    public void GoToPath_BindingControlsBothKeyHandlingAndHint(string jsonValue, string expected)
    {
        var bindings = TestSettings.WithKeybindings($$"""{ "goToPath": {{jsonValue}} }""", out var warning);
        warning.Should().BeNull();
        var available = new HashSet<FileCommand> { FileCommand.GoToPath };

        Format(bindings, available, 380).Should().Be(expected);
        MainWindowInputResolver.Resolve(new Key(KeyCode.L | KeyCode.CtrlMask), bindings, available, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true)
            .FileCommand.Should().BeNull();
        var f9 = MainWindowInputResolver.Resolve(new Key(KeyCode.F9), bindings, available, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true);
        f9.FileCommand.Should().Be(jsonValue == "null" ? null : FileCommand.GoToPath);
    }

    [Fact]
    public void Format_FilterContextReplacesSpaceMarkWithFilterClearAndBackspaceHints()
    {
        var wide = Format(TestSettings.DefaultBindings, AllBarCommands, 460, InputContext.Filter);
        wide.Should().Contain("Esc Clear filter")
            .And.Contain("Backspace Delete char")
            .And.Contain("Alt+P Pin tab")
            .And.Contain("Ctrl+Right Open right")
            .And.Contain("Ctrl+Left Open left")
            .And.NotContain("Space Mark");

        var rebound = TestSettings.WithKeybindings("""{ "filterClear": "F10", "filterBackspace": null }""", out var warning);
        warning.Should().BeNull();
        var customLine = Format(rebound, AllBarCommands, 460, InputContext.Filter);
        customLine.Should().Contain("F10 Clear filter")
            .And.NotContain("Esc Clear filter")
            .And.NotContain("Delete char")
            .And.NotContain("Space Mark");

        var openCustom = TestSettings.WithKeybindings("""{ "openInRightPane": "F8", "openInLeftPane": null, "historyBack": ["F9", "Alt+B"], "historyForward": null }""", out var openWarning);
        openWarning.Should().BeNull();
        var openLine = Format(openCustom, AllBarCommands, 460, InputContext.Pane);
        openLine.Should().Contain("F8 Open right")
            .And.Contain("F9 Back")
            .And.NotContain("Alt+B")
            .And.NotContain("Alt+[")
            .And.NotContain("Forward")
            .And.NotContain("Ctrl+Right")
            .And.NotContain("Open left");
    }

    [Fact]
    public void Format_MarkStepHintsReflectRemappingAndIndependentDisable()
    {
        // Disabling toggleMark keeps both Shift+Down and Shift+Up hints visible
        var noSpace = TestSettings.WithKeybindings("""{ "toggleMark": null }""", out var w1);
        w1.Should().BeNull();
        var noSpaceLine = Format(noSpace, AllBarCommands, 380);
        noSpaceLine.Should().NotContain("Space Mark")
            .And.Contain("Shift+Down Mark down")
            .And.Contain("Shift+Up Mark up");

        // Remapping uses first active shortcut and omitting/disabling each action works independently
        var remapped = TestSettings.WithKeybindings("""
            {
              "toggleMarkAndAdvance": ["Insert", "Alt+Down"],
              "toggleMarkAndRetreat": null
            }
            """, out var w2);
        w2.Should().BeNull();
        var remappedLine = Format(remapped, AllBarCommands, 380);
        remappedLine.Should().Contain("Ins Mark down")
            .And.NotContain("Shift+Down")
            .And.NotContain("Alt+Down")
            .And.NotContain("Mark up");

        var onlyRetreat = TestSettings.WithKeybindings("""
            {
              "toggleMark": null,
              "toggleMarkAndAdvance": null,
              "toggleMarkAndRetreat": "F8"
            }
            """, out var w3);
        w3.Should().BeNull();
        var onlyRetreatLine = Format(onlyRetreat, AllBarCommands, 360);
        onlyRetreatLine.Should().Contain("F8 Mark up")
            .And.NotContain("Mark down")
            .And.NotContain("Space Mark");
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
              "toggleMarkAndAdvance": null,
              "toggleMarkAndRetreat": null,
              "showKeybindings": null,
              "sortByName": null,
              "sortByType": null,
              "sortByDate": null,
              "sortBySize": null,
              "pinTab": null,
              "previousTab": null,
              "nextTab": null,
              "goToTabHome": null,
              "closeTab": null,
              "openInRightPane": null,
              "openInLeftPane": null,
              "historyBack": null,
              "historyForward": null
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
        var line = Format(bindings, available, 80);

        line.Should().Be(" F2 Rename   F9 Copy   F8 New folder");
    }

    [Fact]
    public void Format_DriveSelectorContextUsesResolvedDriveSelectorBindingsAndOmitsDisabled()
    {
        var defaultLine = Format(TestSettings.DefaultBindings, AllBarCommands, 120, InputContext.DriveSelector);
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

        var customLine = Format(custom, AllBarCommands, 120, InputContext.DriveSelector);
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
        var partialLine = Format(partialDisabled, AllBarCommands, 120, InputContext.DriveSelector);
        partialLine.Should().NotContain("A-Z Jump").And.Contain("A-B,D-Z Jump");

        var disabledAndRemapped = TestSettings.WithKeybindings("""
            {
              "driveC": null,
              "driveD": "F8"
            }
            """, out var warn2);
        warn2.Should().BeNull();
        var remappedLine = Format(disabledAndRemapped, AllBarCommands, 120, InputContext.DriveSelector);
        remappedLine.Should().NotContain("A-Z Jump").And.Contain("A-B,E-Z,F8 Jump");

        // All drive letters disabled except driveD -> F8
        var onlyOneRemappedEntries = Enumerable.Range(0, 26)
            .Select(i => (char)('A' + i))
            .Select(ch => ch == 'D' ? "\"driveD\": \"F8\"" : $"\"drive{ch}\": null");
        var onlyOneRemapped = TestSettings.WithKeybindings("{" + string.Join(',', onlyOneRemappedEntries) + "}", out var warn3);
        warn3.Should().BeNull();
        var singleLine = Format(onlyOneRemapped, AllBarCommands, 120, InputContext.DriveSelector);
        singleLine.Should().NotContain("A-Z Jump").And.Contain("F8 Jump");

        // All 26 drive letters disabled -> Jump hint omitted
        var allDisabledEntries = Enumerable.Range(0, 26)
            .Select(i => $"\"drive{(char)('A' + i)}\": null");
        var allDisabled = TestSettings.WithKeybindings("{" + string.Join(',', allDisabledEntries) + "}", out var warn4);
        warn4.Should().BeNull();
        var disabledLine = Format(allDisabled, AllBarCommands, 120, InputContext.DriveSelector);
        disabledLine.Should().NotContain("Jump");
    }

    [Fact]
    public void Format_ShortensLabelsThenDropsWholeHintsWithoutCuttingModifiers()
    {
        var narrow = Format(TestSettings.DefaultBindings, AllBarCommands, 64);
        TerminalText.MeasureColumns(narrow).Should().BeLessThanOrEqualTo(64);
        narrow.Should().Contain("Shift+Del");

        var veryNarrow = Format(TestSettings.DefaultBindings, AllBarCommands, 25);
        TerminalText.MeasureColumns(veryNarrow).Should().BeLessThanOrEqualTo(25);
        veryNarrow.Should().NotContain("Shift+");
        veryNarrow.Should().StartWith(" F2 ");
    }
}

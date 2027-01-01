using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Input;

public sealed class FilterInputTests
{
    private static readonly HashSet<FileCommand> AllCommands = Enum.GetValues<FileCommand>().ToHashSet();

    [Fact]
    public void Resolve_FirstPrintableCharacterStartsFilterAndRespectsTypeToFilterSetting()
    {
        var bindings = TestSettings.DefaultBindings;
        var key = new Key(KeyCode.R) { BaseLayoutKeyCode = KeyCode.R, AssociatedText = "r" };

        var enabled = MainWindowInputResolver.Resolve(
            key, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: false, typeToFilter: true);
        enabled.Kind.Should().Be(MainWindowResolutionKind.FilterText);
        enabled.FilterText.Should().Be("r");

        var disabled = MainWindowInputResolver.Resolve(
            key, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: false, typeToFilter: false);
        disabled.Kind.Should().Be(MainWindowResolutionKind.Unhandled);
    }

    [Fact]
    public void Resolve_SpaceMarksOutsideFilterAndTypesSpaceInsideFilter()
    {
        var bindings = TestSettings.DefaultBindings;
        var space = new Key(KeyCode.Space) { AssociatedText = " " };

        MainWindowInputResolver.Resolve(
            space, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: false, typeToFilter: true)
            .Navigation.Should().Be(NavigationCommand.ToggleMark);

        var inFilter = MainWindowInputResolver.Resolve(
            space, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true);
        inFilter.Kind.Should().Be(MainWindowResolutionKind.FilterText);
        inFilter.FilterText.Should().Be(" ");
    }

    [Fact]
    public void Resolve_BackspaceAndEscSwitchBetweenPaneAndFilterActions()
    {
        var bindings = TestSettings.DefaultBindings;

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.Backspace), bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: false, typeToFilter: true)
            .Navigation.Should().Be(NavigationCommand.Parent);

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.Backspace), bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.FilterBackspace);

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.Esc), bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: false, typeToFilter: true)
            .FileCommand.Should().Be(FileCommand.CancelOperation);

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.Esc), bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.FilterClear);
    }

    [Fact]
    public void Resolve_NullFilterBindingsLeaveBackspaceAndEscUnboundWithoutFallback()
    {
        var bindings = TestSettings.WithKeybindings(
            """{ "filterBackspace": null, "filterClear": null }""",
            out var warning);
        warning.Should().BeNull();

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.Backspace), bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.Unhandled);

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.Esc), bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.Unhandled);
    }

    [Fact]
    public void Resolve_PreservesLayoutTextShiftAndAltGrAndRejectsControlAndFunctionKeys()
    {
        var bindings = TestSettings.DefaultBindings;

        // Russian layout with Shift produces uppercase Cyrillic text
        var ruShift = new Key(KeyCode.R | KeyCode.ShiftMask) { BaseLayoutKeyCode = KeyCode.R, AssociatedText = "К" };
        var ruResult = MainWindowInputResolver.Resolve(
            ruShift, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: false, typeToFilter: true);
        ruResult.Kind.Should().Be(MainWindowResolutionKind.FilterText);
        ruResult.FilterText.Should().Be("К");

        // AltGr character enters filter even when the same character is bound as a shortcut
        var boundSpace = TestSettings.WithKeybindings("""{ "rename": "Space", "toggleMark": null }""", out var warning);
        warning.Should().BeNull();
        var altGrSpace = new AltGrKey(' ');
        var altGrResult = MainWindowInputResolver.Resolve(
            altGrSpace, boundSpace, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: false, typeToFilter: true);
        altGrResult.Kind.Should().Be(MainWindowResolutionKind.FilterText);
        altGrResult.FilterText.Should().Be(" ");

        // Ctrl+letter, Alt+letter, control characters, and navigation/function keys are never filter text
        foreach (var nonText in new[]
        {
            new Key(KeyCode.Z | KeyCode.CtrlMask),
            new Key(KeyCode.Z | KeyCode.AltMask),
            new Key(KeyCode.F12),
            new Key(KeyCode.Insert),
            new Key(KeyCode.Null) { AssociatedText = "\u001b[A" },
            new Key(KeyCode.Null) { AssociatedText = "\r" },
            new Key(KeyCode.Null) { AssociatedText = "\u0003" }
        })
        {
            MainWindowInputResolver.TryExtractFilterText(nonText, out _).Should().BeFalse();
        }
    }

    [Fact]
    public void Resolve_BoundLetterExecutesCommandAndUnavailableCommandSwallowsWithoutTyping()
    {
        var bindings = TestSettings.WithKeybindings("""{ "copy": "C", "rename": "R" }""", out var warning);
        warning.Should().BeNull();

        // When Copy is available, pressing physical C (even on RU layout) triggers Copy instead of typing
        var ruC = new Key(KeyCode.C) { BaseLayoutKeyCode = KeyCode.C, AssociatedText = "с" };
        MainWindowInputResolver.Resolve(
            ruC, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .FileCommand.Should().Be(FileCommand.Copy);

        // When Copy is temporarily unavailable (not in availableCommands), pressing C is swallowed and NOT typed into filter!
        MainWindowInputResolver.Resolve(
            ruC, bindings, new HashSet<FileCommand>(), hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.Swallowed);
    }

    [Fact]
    public void Resolve_SequentialEscDuringOperationClearsFilterBeforeCancellingOperation()
    {
        var bindings = TestSettings.DefaultBindings;
        var filterActive = true;
        var cleared = 0;
        var fileCommands = new List<FileCommand>();

        TerminalApp.HandleMainWindowKeyDown(
            new Key(KeyCode.Esc),
            bindings,
            AllCommands,
            hasCoordinator: true,
            onQuit: () => throw new InvalidOperationException(),
            onNavigation: _ => throw new InvalidOperationException(),
            onFileCommand: fileCommands.Add,
            isFilterActive: filterActive,
            typeToFilter: true,
            onFilterClear: () =>
            {
                cleared++;
                filterActive = false;
            });

        cleared.Should().Be(1);
        fileCommands.Should().BeEmpty();

        TerminalApp.HandleMainWindowKeyDown(
            new Key(KeyCode.Esc),
            bindings,
            AllCommands,
            hasCoordinator: true,
            onQuit: () => throw new InvalidOperationException(),
            onNavigation: _ => throw new InvalidOperationException(),
            onFileCommand: fileCommands.Add,
            isFilterActive: filterActive,
            typeToFilter: true,
            onFilterClear: () => cleared++);

        cleared.Should().Be(1);
        fileCommands.Should().Equal(FileCommand.CancelOperation);
    }

    [Fact]
    public void Help_ListsFilterActionsAndPaneOnlyShortcuts()
    {
        var entries = KeybindingsHelpFormatter.BuildEntries(TestSettings.DefaultBindings, AllCommands, innerWidth: 200);

        entries.Where(e => e.Action == KeyAction.FilterBackspace)
            .Should().ContainSingle().Which.Text.Should().Contain("Backspace");
        entries.Where(e => e.Action == KeyAction.FilterClear)
            .Should().ContainSingle().Which.Text.Should().Contain("Esc");
        entries.Where(e => e.Action == KeyAction.Parent)
            .Should().ContainSingle().Which.Text.Should().Contain("Backspace");
        entries.Where(e => e.Action == KeyAction.ToggleMark)
            .Should().ContainSingle().Which.Text.Should().Contain("Space");
        entries.Where(e => e.Action == KeyAction.CancelOperation)
            .Should().ContainSingle().Which.Text.Should().Contain("Esc");
    }

    [Fact]
    public void Resolve_RemappedAndDisabledExpandAppliesInFilterContextWithoutFallback()
    {
        var remapped = TestSettings.WithKeybindings("""{ "expand": "F4" }""", out var remapWarning);
        remapWarning.Should().BeNull();

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.F4), remapped, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .Navigation.Should().Be(NavigationCommand.Expand);

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.CursorRight), remapped, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.Unhandled);

        var disabled = TestSettings.WithKeybindings("""{ "expand": null }""", out var disableWarning);
        disableWarning.Should().BeNull();

        MainWindowInputResolver.Resolve(
            new Key(KeyCode.CursorRight), disabled, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.Unhandled);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    public void FormatFilterBar_PreservesTrailingWideGraphemeAtNarrowWidths(int width)
    {
        var formatted = Paelyx.Twyx.Terminal.Rendering.DirectoryPaneFormatter.FormatFilterBar("abcdef中", 1, width);
        formatted.Should().EndWith("中 · 1");
        Paelyx.Twyx.Terminal.Rendering.TerminalText.MeasureColumns(formatted).Should().BeLessThanOrEqualTo(width);
    }

    [Fact]
    public void Help_HidesFilterActionsWhenTypeToFilterIsDisabled()
    {
        var entries = KeybindingsHelpFormatter.BuildEntries(
            TestSettings.DefaultBindings,
            AllCommands,
            innerWidth: 200,
            typeToFilter: false);

        entries.Should().NotContain(e => e.Action == KeyAction.FilterBackspace);
        entries.Should().NotContain(e => e.Action == KeyAction.FilterClear);
        entries.Where(e => e.Action == KeyAction.Parent)
            .Should().ContainSingle().Which.Text.Should().NotContain("(Pane)");
    }

    [Fact]
    public void Resolve_DigitsFilterOutsideDriveSelectorAndSelectPositionInsideDriveSelector()
    {
        var bindings = TestSettings.DefaultBindings;
        var digit2 = new Key(KeyCode.D2) { BaseLayoutKeyCode = KeyCode.D2, AssociatedText = "2" };
        var digit0 = new Key(KeyCode.D0) { BaseLayoutKeyCode = KeyCode.D0, AssociatedText = "0" };

        var paneResult = MainWindowInputResolver.Resolve(
            digit2, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: false, typeToFilter: true);
        paneResult.Kind.Should().Be(MainWindowResolutionKind.FilterText);
        paneResult.FilterText.Should().Be("2");

        var filterResult = MainWindowInputResolver.Resolve(
            digit0, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true);
        filterResult.Kind.Should().Be(MainWindowResolutionKind.FilterText);
        filterResult.FilterText.Should().Be("0");

        var selectorResult = MainWindowInputResolver.Resolve(
            digit2, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: true, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true);
        selectorResult.Kind.Should().Be(MainWindowResolutionKind.SelectDriveByPosition);
        selectorResult.DrivePosition.Should().Be(2);

        var selectorZero = MainWindowInputResolver.Resolve(
            digit0, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: true, canSelectDrive: true,
            isFilterActive: true, typeToFilter: true);
        selectorZero.Kind.Should().Be(MainWindowResolutionKind.Swallowed);
    }

    [Fact]
    public void Resolve_BracketsTypeInFilterWhileAltBracketsDispatchHistory()
    {
        var bindings = TestSettings.DefaultBindings;

        foreach (var (vk, ch, shift) in new[]
        {
            ((KeyCode)'[', "[", false),
            ((KeyCode)']', "]", false),
            ((KeyCode)'[', "{", true),
            ((KeyCode)']', "}", true),
            ((KeyCode)'[', "х", false),
            ((KeyCode)']', "ъ", false),
            ((KeyCode)'[', "Х", true),
            ((KeyCode)']', "Ъ", true)
        })
        {
            var key = new Key(vk | (shift ? KeyCode.ShiftMask : KeyCode.Null))
            {
                BaseLayoutKeyCode = vk,
                AssociatedText = ch
            };
            var res = MainWindowInputResolver.Resolve(
                key, bindings, AllCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true,
                isFilterActive: true, typeToFilter: true);
            res.Kind.Should().Be(MainWindowResolutionKind.FilterText);
            res.FilterText.Should().Be(ch);
        }

        var altBack = new Key((KeyCode)'[' | KeyCode.AltMask) { BaseLayoutKeyCode = (KeyCode)'[', AssociatedText = "х" };
        var altFwd = new Key((KeyCode)']' | KeyCode.AltMask) { BaseLayoutKeyCode = (KeyCode)']', AssociatedText = "ъ" };
        MainWindowInputResolver.Resolve(altBack, bindings, AllCommands, true, false, true, isFilterActive: true, typeToFilter: true)
            .Navigation.Should().Be(NavigationCommand.HistoryBack);
        MainWindowInputResolver.Resolve(altFwd, bindings, AllCommands, true, false, true, isFilterActive: true, typeToFilter: true)
            .Navigation.Should().Be(NavigationCommand.HistoryForward);
    }
}

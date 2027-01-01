using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Input;

public class KeyBindingsTests
{
    private static readonly HashSet<FileCommand> AllFileCommands = Enum.GetValues<FileCommand>().ToHashSet();

    private static NavigationCommand? ResolveNavigation(CommandKeyBindings bindings, Key key) =>
        MainWindowInputResolver.Resolve(key, bindings, AllFileCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true).Navigation;

    private static FileCommand? ResolveFileCommand(CommandKeyBindings bindings, Key key) =>
        MainWindowInputResolver.Resolve(key, bindings, AllFileCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true).FileCommand;

    [Fact]
    public void EmbeddedDefaults_BindsEveryActionInCatalogWithExpectedRevisedDefaults()
    {
        var bindings = TestSettings.DefaultBindings;

        foreach (var descriptor in KeyActionCatalog.All)
        {
            foreach (var leaf in KeyActionCatalog.LeafContexts)
            {
                if (!descriptor.Contexts.HasFlag(leaf))
                    continue;

                bindings.GetGestures(leaf, descriptor.Action)
                    .Should().NotBeEmpty($"action '{descriptor.Id}' should have a default binding in {leaf}");
            }
        }

        // Five revised defaults + F1 help + favorites defaults in Pane/Filter/FavoritesList
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByName)!.Value.Format().Should().Be("Alt+N");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByType)!.Value.Format().Should().Be("Alt+T");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByDate)!.Value.Format().Should().Be("Alt+D");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortBySize)!.Value.Format().Should().Be("Alt+S");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFile)!.Value.Format().Should().Be("Ctrl+N");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ShowKeybindings)!.Value.Format().Should().Be("F1");

        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ShowFavorites)!.Value.Format().Should().Be("Ctrl+D");
        bindings.GetPrimaryGesture(InputContext.Filter, KeyAction.ShowFavorites)!.Value.Format().Should().Be("Ctrl+D");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.AddFavorite)!.Value.Format().Should().Be("Ctrl+Shift+D");
        bindings.GetPrimaryGesture(InputContext.Filter, KeyAction.AddFavorite)!.Value.Format().Should().Be("Ctrl+Shift+D");
        bindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.OpenFavorite)!.Value.Format().Should().Be("Enter");
        bindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.RenameFavorite)!.Value.Format().Should().Be("F2");
        bindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.RemoveFavorite)!.Value.Format().Should().Be("Del");
        bindings.GetGestures(InputContext.FavoritesList, KeyAction.ListClose).Should().BeEmpty();
        bindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.ShowFullPath)!.Value.Format().Should().Be("F3");
        bindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.DialogNextControl)!.Value.Format().Should().Be("Tab");
        bindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.DialogPreviousControl)!.Value.Format().Should().Be("Shift+Tab");
        bindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.DialogCancel)!.Value.Format().Should().Be("Esc");
        bindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.ShowKeybindings)!.Value.Format().Should().Be("F1");
        bindings.TryGetAction(InputContext.DriveSelector, new KeyGesture(KeyCode.D, Ctrl: true), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DriveSelector, new KeyGesture(KeyCode.D, Ctrl: true, Shift: true), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DialogTextField, new KeyGesture(KeyCode.D, Ctrl: true), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DialogTextField, new KeyGesture(KeyCode.D, Ctrl: true, Shift: true), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.GoToPath, new KeyGesture(KeyCode.D, Ctrl: true), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.FavoritesList, new KeyGesture(KeyCode.D, Ctrl: true), out _).Should().BeFalse();

        // Preserved file operation defaults (verify both primary gesture and dispatched FileCommand)
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Rename)!.Value.Format().Should().Be("F2");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.GoToPath)!.Value.Format().Should().Be("Ctrl+L");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F5");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Move)!.Value.Format().Should().Be("F6");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFolder)!.Value.Format().Should().Be("F7");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Recycle)!.Value.Format().Should().Be("Del");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.DeletePermanently)!.Value.Format().Should().Be("Shift+Del");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CancelOperation)!.Value.Format().Should().Be("Esc");

        ResolveFileCommand(bindings, new Key(KeyCode.F2)).Should().Be(FileCommand.Rename);
        ResolveFileCommand(bindings, new Key(KeyCode.L | KeyCode.CtrlMask)).Should().Be(FileCommand.GoToPath);
        ResolveFileCommand(bindings, new Key(KeyCode.F5)).Should().Be(FileCommand.Copy);
        ResolveFileCommand(bindings, new Key(KeyCode.F6)).Should().Be(FileCommand.Move);
        ResolveFileCommand(bindings, new Key(KeyCode.F7)).Should().Be(FileCommand.NewFolder);
        ResolveFileCommand(bindings, new Key(KeyCode.Delete)).Should().Be(FileCommand.Recycle);
        ResolveFileCommand(bindings, new Key(KeyCode.Delete | KeyCode.ShiftMask)).Should().Be(FileCommand.DeletePermanently);
        ResolveFileCommand(bindings, new Key(KeyCode.N | KeyCode.CtrlMask)).Should().Be(FileCommand.NewFile);
        ResolveFileCommand(bindings, new Key(KeyCode.Esc)).Should().Be(FileCommand.CancelOperation);

        // Marking defaults
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMark)!.Value.Format().Should().Be("Space");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMarkAndAdvance)!.Value.Format().Should().Be("Shift+Down");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMarkAndRetreat)!.Value.Format().Should().Be("Shift+Up");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.MarkAll)!.Value.Format().Should().Be("Ctrl+A");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ClearMarks)!.Value.Format().Should().Be("Ctrl+Shift+A");

        // Insert is free in Pane; Shift+Down and Shift+Up dispatch in Pane
        bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.Insert), out _).Should().BeFalse();
        ResolveNavigation(bindings, new Key(KeyCode.CursorDown | KeyCode.ShiftMask)).Should().Be(NavigationCommand.ToggleMarkAndAdvance);
        ResolveNavigation(bindings, new Key(KeyCode.CursorUp | KeyCode.ShiftMask)).Should().Be(NavigationCommand.ToggleMarkAndRetreat);

        // Russian physical layout Ctrl+Ф -> MarkAll, Ctrl+Shift+Ф -> ClearMarks
        var ruCtrlA = new Key((KeyCode)'ф' | KeyCode.CtrlMask) { BaseLayoutKeyCode = (KeyCode)'a' };
        ResolveNavigation(bindings, ruCtrlA).Should().Be(NavigationCommand.MarkAll);
        var ruCtrlShiftA = new Key((KeyCode)'ф' | KeyCode.CtrlMask | KeyCode.ShiftMask) { BaseLayoutKeyCode = (KeyCode)'a' };
        ResolveNavigation(bindings, ruCtrlShiftA).Should().Be(NavigationCommand.ClearMarks);

        // Mark actions must NOT be bound in DriveSelector, DialogTextField, or GoToPath;
        // DialogList keeps Shift+Up / Shift+Down for listUp / listDown
        bindings.TryGetAction(InputContext.DriveSelector, new Key(KeyCode.Space), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DriveSelector, new Key(KeyCode.CursorDown | KeyCode.ShiftMask), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DriveSelector, new Key(KeyCode.CursorUp | KeyCode.ShiftMask), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DialogTextField, new Key(KeyCode.Space), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DialogTextField, new Key(KeyCode.A | KeyCode.CtrlMask), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DialogTextField, new Key(KeyCode.CursorDown | KeyCode.ShiftMask), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DialogTextField, new Key(KeyCode.CursorUp | KeyCode.ShiftMask), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.GoToPath, new Key(KeyCode.CursorDown | KeyCode.ShiftMask), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.GoToPath, new Key(KeyCode.CursorUp | KeyCode.ShiftMask), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.DialogList, new Key(KeyCode.CursorUp | KeyCode.ShiftMask), out var listUpAction).Should().BeTrue();
        listUpAction.Should().Be(KeyAction.ListUp);
        bindings.TryGetAction(InputContext.DialogList, new Key(KeyCode.CursorDown | KeyCode.ShiftMask), out var listDownAction).Should().BeTrue();
        listDownAction.Should().Be(KeyAction.ListDown);
    }

    [Fact]
    public void OpenInOppositePane_SupportsRemappingArraysDisableInheritanceConflictsAndContextIsolation()
    {
        var defaults = TestSettings.DefaultBindings;
        defaults.GetPrimaryGesture(InputContext.Pane, KeyAction.OpenInRightPane)!.Value.Format().Should().Be("Ctrl+Right");
        defaults.GetPrimaryGesture(InputContext.Pane, KeyAction.OpenInLeftPane)!.Value.Format().Should().Be("Ctrl+Left");
        defaults.GetPrimaryGesture(InputContext.Filter, KeyAction.OpenInRightPane)!.Value.Format().Should().Be("Ctrl+Right");
        defaults.GetPrimaryGesture(InputContext.Filter, KeyAction.OpenInLeftPane)!.Value.Format().Should().Be("Ctrl+Left");

        // Context isolation: Ctrl+Left / Ctrl+Right are NOT bound in DriveSelector, DialogTextField, GoToPath, or FavoritesList.
        foreach (var context in new[] { InputContext.DriveSelector, InputContext.DialogTextField, InputContext.GoToPath, InputContext.FavoritesList })
        {
            defaults.TryGetAction(context, new Key(KeyCode.CursorRight | KeyCode.CtrlMask), out _).Should().BeFalse();
            defaults.TryGetAction(context, new Key(KeyCode.CursorLeft | KeyCode.CtrlMask), out _).Should().BeFalse();
        }

        // Remapping array for right direction, disabling left direction.
        var remapped = TestSettings.WithKeybindings("""
            {
              "openInRightPane": ["F8", "Alt+Right"],
              "openInLeftPane": null
            }
            """, out var remapWarning);
        remapWarning.Should().BeNull();
        ResolveNavigation(remapped, new Key(KeyCode.CursorRight | KeyCode.CtrlMask)).Should().BeNull();
        ResolveNavigation(remapped, new Key(KeyCode.CursorLeft | KeyCode.CtrlMask)).Should().BeNull();
        ResolveNavigation(remapped, new Key(KeyCode.F8)).Should().Be(NavigationCommand.OpenInRightPane);
        ResolveNavigation(remapped, new Key(KeyCode.CursorRight | KeyCode.AltMask)).Should().Be(NavigationCommand.OpenInRightPane);

        // Older config explicitly binding Ctrl+Right wins over inherited openInRightPane default with warning.
        var conflict = TestSettings.WithKeybindings("""{ "refresh": "Ctrl+Right" }""", out var conflictWarning);
        conflictWarning.Should().NotBeNull();
        conflictWarning!.Reason.Should().Contain("openInRightPane").And.Contain("refresh");
        ResolveNavigation(conflict, new Key(KeyCode.CursorRight | KeyCode.CtrlMask)).Should().Be(NavigationCommand.Refresh);
        ResolveNavigation(conflict, new Key(KeyCode.CursorLeft | KeyCode.CtrlMask)).Should().Be(NavigationCommand.OpenInLeftPane);
    }

    [Fact]
    public void FolderHistory_SupportsRemappingArraysDisableConflictsContextIsolationAndFreeAltArrows()
    {
        var defaults = TestSettings.DefaultBindings;
        defaults.GetPrimaryGesture(InputContext.Pane, KeyAction.HistoryBack)!.Value.Format().Should().Be("Alt+[");
        defaults.GetPrimaryGesture(InputContext.Pane, KeyAction.HistoryForward)!.Value.Format().Should().Be("Alt+]");
        defaults.GetPrimaryGesture(InputContext.Filter, KeyAction.HistoryBack)!.Value.Format().Should().Be("Alt+[");
        defaults.GetPrimaryGesture(InputContext.Filter, KeyAction.HistoryForward)!.Value.Format().Should().Be("Alt+]");

        // Alt+Left and Alt+Right stay free (not bound by default and not fallbacks).
        defaults.TryGetAction(InputContext.Pane, new Key(KeyCode.CursorLeft | KeyCode.AltMask), out _).Should().BeFalse();
        defaults.TryGetAction(InputContext.Pane, new Key(KeyCode.CursorRight | KeyCode.AltMask), out _).Should().BeFalse();

        // Context isolation: Alt+[ / Alt+] are NOT bound in DriveSelector, DialogTextField, GoToPath, or FavoritesList.
        foreach (var context in new[] { InputContext.DriveSelector, InputContext.DialogTextField, InputContext.GoToPath, InputContext.FavoritesList })
        {
            defaults.TryGetAction(context, new Key((KeyCode)'[' | KeyCode.AltMask), out _).Should().BeFalse();
            defaults.TryGetAction(context, new Key((KeyCode)']' | KeyCode.AltMask), out _).Should().BeFalse();
        }

        // Array remapping + single remap removes old triggers.
        var remapped = TestSettings.WithKeybindings("""
            {
              "historyBack": ["F8", "Alt+B"],
              "historyForward": "F9"
            }
            """, out var remapWarning);
        remapWarning.Should().BeNull();
        ResolveNavigation(remapped, new Key((KeyCode)'[' | KeyCode.AltMask)).Should().BeNull();
        ResolveNavigation(remapped, new Key((KeyCode)']' | KeyCode.AltMask)).Should().BeNull();
        ResolveNavigation(remapped, new Key(KeyCode.F8)).Should().Be(NavigationCommand.HistoryBack);
        ResolveNavigation(remapped, new Key(KeyCode.B | KeyCode.AltMask)).Should().Be(NavigationCommand.HistoryBack);
        ResolveNavigation(remapped, new Key(KeyCode.F9)).Should().Be(NavigationCommand.HistoryForward);

        // Disable individually with null.
        var backDisabled = TestSettings.WithKeybindings("""{ "historyBack": null }""", out var backWarn);
        backWarn.Should().BeNull();
        backDisabled.GetGestures(InputContext.Pane, KeyAction.HistoryBack).Should().BeEmpty();
        backDisabled.GetPrimaryGesture(InputContext.Pane, KeyAction.HistoryForward)!.Value.Format().Should().Be("Alt+]");

        var fwdDisabled = TestSettings.WithKeybindings("""{ "historyForward": null }""", out var fwdWarn);
        fwdWarn.Should().BeNull();
        fwdDisabled.GetGestures(InputContext.Pane, KeyAction.HistoryForward).Should().BeEmpty();
        fwdDisabled.GetPrimaryGesture(InputContext.Pane, KeyAction.HistoryBack)!.Value.Format().Should().Be("Alt+[");

        // Explicit binding wins over inherited default with warning.
        var inheritedConflict = TestSettings.WithKeybindings("""{ "refresh": "Alt+[" }""", out var inhWarn);
        inhWarn.Should().NotBeNull();
        inhWarn!.Reason.Should().Contain("historyBack").And.Contain("refresh");
        ResolveNavigation(inheritedConflict, new Key((KeyCode)'[' | KeyCode.AltMask)).Should().Be(NavigationCommand.Refresh);

        // Two explicit bindings on same key disable that key in overlapping contexts.
        var explicitConflict = TestSettings.WithKeybindings("""{ "historyBack": "F8", "historyForward": "F8" }""", out var expWarn);
        expWarn.Should().NotBeNull();
        expWarn!.Reason.Should().Contain("historyBack").And.Contain("historyForward");
        explicitConflict.GetGestures(InputContext.Pane, KeyAction.HistoryBack).Should().BeEmpty();
        explicitConflict.GetGestures(InputContext.Pane, KeyAction.HistoryForward).Should().BeEmpty();

        // Duplicate literal bracket entries in array are rejected.
        var dup = TestSettings.WithKeybindings("""{ "historyBack": ["Alt+[", "alt+["] }""", out var dupWarn);
        dupWarn.Should().NotBeNull();
        dupWarn!.Reason.Should().Contain("Duplicate");
        dup.GetGestures(InputContext.Pane, KeyAction.HistoryBack).Should().BeEmpty();
    }

    [Theory]
    [InlineData(KeyCode.L, KeyCode.Null, false, false)]
    [InlineData((KeyCode)'д', (KeyCode)'l', true, false)]
    [InlineData((KeyCode)'д', (KeyCode)'l', false, true)]
    public void GoToPath_UsesPhysicalKeyWithoutRequiringFileOperationsAndRespectsDriveSelection(
        KeyCode code, KeyCode physical, bool hasCoordinator, bool selectingDrive)
    {
        var key = new Key(code | KeyCode.CtrlMask) { BaseLayoutKeyCode = physical };
        var calls = new List<FileCommand>();

        TerminalApp.HandleMainWindowKeyDown(key, TestSettings.DefaultBindings, new HashSet<FileCommand> { FileCommand.GoToPath },
            hasCoordinator, () => throw new InvalidOperationException(), _ => throw new InvalidOperationException(),
            calls.Add, isSelectingDrive: selectingDrive);

        key.Handled.Should().BeTrue();
        if (selectingDrive)
            calls.Should().BeEmpty();
        else
            calls.Should().Equal(FileCommand.GoToPath);
    }

    [Theory]
    [InlineData("delete", "Del")]
    [InlineData("DEL", "Del")]
    [InlineData("shift+delete", "Shift+Del")]
    [InlineData("Shift+Ctrl+n", "Ctrl+Shift+N")]
    [InlineData("alt+ctrl+shift+f9", "Ctrl+Alt+Shift+F9")]
    [InlineData("escape", "Esc")]
    [InlineData("return", "Enter")]
    [InlineData("pgup", "PageUp")]
    [InlineData("pgdn", "PageDown")]
    [InlineData("[", "[")]
    [InlineData("]", "]")]
    [InlineData("alt+[", "Alt+[")]
    [InlineData("ALT+]", "Alt+]")]
    [InlineData("shift+alt+[", "Alt+Shift+[")]
    public void TryParse_NormalizesCaseModifierOrderAndSynonyms(string input, string expectedFormatted)
    {
        KeyGesture.TryParse(input, out var gesture, out var error).Should().BeTrue(error);
        var formatted = gesture.Format();
        formatted.Should().Be(expectedFormatted);
        KeyGesture.TryParse(formatted, out var roundTripped, out var roundTripError).Should().BeTrue(roundTripError);
        roundTripped.Should().Be(gesture);
    }

    [Fact]
    public void IsReservedForTextEditing_ProtectsUnmodifiedAndShiftBracketsButAllowsAltBrackets()
    {
        KeyActionCatalog.IsReservedForTextEditing(new KeyGesture((KeyCode)'[')).Should().BeTrue();
        KeyActionCatalog.IsReservedForTextEditing(new KeyGesture((KeyCode)']')).Should().BeTrue();
        KeyActionCatalog.IsReservedForTextEditing(new KeyGesture((KeyCode)'[', Shift: true)).Should().BeTrue();
        KeyActionCatalog.IsReservedForTextEditing(new KeyGesture((KeyCode)']', Shift: true)).Should().BeTrue();
        KeyActionCatalog.IsReservedForTextEditing(new KeyGesture((KeyCode)'[', Alt: true)).Should().BeFalse();
        KeyActionCatalog.IsReservedForTextEditing(new KeyGesture((KeyCode)']', Alt: true)).Should().BeFalse();
        KeyActionCatalog.IsReservedForTextEditing(new KeyGesture((KeyCode)'[', Ctrl: true)).Should().BeFalse();
    }

    [Fact]
    public void Build_SupportsOverrideArrayAndNullDisableAndRemovesOldTriggers()
    {
        var bindings = TestSettings.WithKeybindings("""
            {
              "showKeybindings": ["F4", "Ctrl+H"],
              "copy": "F9",
              "deletePermanently": null,
              "quit": "F10"
            }
            """, out var warning);

        warning.Should().BeNull();
        bindings.GetGestures(InputContext.Pane, KeyAction.ShowKeybindings)
            .Select(g => g.Format()).Should().Equal("F4", "Ctrl+H");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F9");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.DeletePermanently).Should().BeNull();
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Quit)!.Value.Format().Should().Be("F10");

        // Old triggers removed
        bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.F1), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.F5), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.Q | KeyCode.CtrlMask), out _).Should().BeFalse();
        bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.Delete | KeyCode.ShiftMask), out _).Should().BeFalse();

        // New triggers active
        bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.F4), out var help1).Should().BeTrue();
        help1.Should().Be(KeyAction.ShowKeybindings);
        bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.H | KeyCode.CtrlMask), out var help2).Should().BeTrue();
        help2.Should().Be(KeyAction.ShowKeybindings);
        ResolveFileCommand(bindings, new Key(KeyCode.F9)).Should().Be(FileCommand.Copy);
    }

    [Fact]
    public void TryGetAction_MatchesPhysicalLetterAcrossLayoutsAndRequiresExactModifiers()
    {
        var bindings = TestSettings.DefaultBindings;

        // Russian layout Ctrl+Т (physical Ctrl+N) -> NewFile
        var ruCtrlN = new Key((KeyCode)'т' | KeyCode.CtrlMask) { BaseLayoutKeyCode = (KeyCode)'n' };
        ResolveFileCommand(bindings, ruCtrlN).Should().Be(FileCommand.NewFile);

        // Russian layout Alt+Т (physical Alt+N) -> SortByName
        var ruAltN = new Key((KeyCode)'т' | KeyCode.AltMask) { BaseLayoutKeyCode = (KeyCode)'n' };
        ResolveNavigation(bindings, ruAltN).Should().Be(NavigationCommand.SortByName);

        // Extra modifiers must not match
        ResolveFileCommand(bindings, new Key(KeyCode.N | KeyCode.CtrlMask | KeyCode.ShiftMask)).Should().BeNull();
        ResolveFileCommand(bindings, new Key(KeyCode.N | KeyCode.CtrlMask | KeyCode.AltMask)).Should().BeNull();
        ResolveFileCommand(bindings, new Key(KeyCode.Delete | KeyCode.CtrlMask)).Should().BeNull();
        ResolveFileCommand(bindings, new Key(KeyCode.Delete | KeyCode.ShiftMask | KeyCode.CtrlMask)).Should().BeNull();
        ResolveFileCommand(bindings, new Key(KeyCode.Delete | KeyCode.ShiftMask)).Should().Be(FileCommand.DeletePermanently);
    }

    [Fact]
    public void Build_AllowsCleanSwapOfTwoDefaultShortcutsWithoutWarning()
    {
        var bindings = TestSettings.WithKeybindings("""
            {
              "copy": "F6",
              "move": "F5"
            }
            """, out var warning);

        warning.Should().BeNull();
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F6");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Move)!.Value.Format().Should().Be("F5");
    }

    [Fact]
    public void Build_ExplicitConflictDisablesOnlyDisputedGestureOrderIndependentlyAndKeepsSecondary()
    {
        var first = TestSettings.WithKeybindings("""{ "copy": ["F9", "F8"], "move": "F9" }""", out var warn1);
        var second = TestSettings.WithKeybindings("""{ "move": "F9", "copy": ["F9", "F8"] }""", out var warn2);

        foreach (var (bindings, warning) in new[] { (first, warn1), (second, warn2) })
        {
            warning.Should().NotBeNull();
            warning!.UsedDefaults.Should().BeFalse();
            warning.Reason.Should().ContainAll("Pane", "F9", "copy", "move", "--reset-keybindings");
            bindings.GetGestures(InputContext.Pane, KeyAction.Copy).Select(g => g.Format()).Should().Equal("F8");
            bindings.GetGestures(InputContext.Pane, KeyAction.Move).Should().BeEmpty();
            bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.F9), out _).Should().BeFalse();
            bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.F5), out _).Should().BeFalse();
            bindings.TryGetAction(InputContext.Pane, new Key(KeyCode.F6), out _).Should().BeFalse();
        }
    }

    [Fact]
    public void Build_InheritedConflictSkipsOnlyConflictingGestureAndPreservesNonConflictingSecondary()
    {
        var bindings = TestSettings.WithKeybindings("""{ "showKeybindings": "Enter" }""", out var warning);

        warning.Should().NotBeNull();
        warning!.UsedDefaults.Should().BeFalse();
        warning.Reason.Should().ContainAll("Enter", "showKeybindings", "dialogActivate", "Space", "--reset-keybindings");

        // In DialogButton, dialogActivate defaults to [Enter, Space]: Enter is skipped, Space stays active!
        bindings.GetGestures(InputContext.DialogButton, KeyAction.DialogActivate).Select(g => g.Format()).Should().Equal("Space");
        bindings.GetGestures(InputContext.DialogButton, KeyAction.ShowKeybindings).Select(g => g.Format()).Should().Equal("Enter");

        // In Pane, open defaults to [Enter]: left unbound
        bindings.GetGestures(InputContext.Pane, KeyAction.Open).Should().BeEmpty();
        bindings.GetGestures(InputContext.Pane, KeyAction.ShowKeybindings).Select(g => g.Format()).Should().Equal("Enter");
    }

    [Fact]
    public void Build_ConflictInOneContextPreservesBindingInNonOverlappingContexts()
    {
        var bindings = TestSettings.WithKeybindings("""{ "showKeybindings": "F5", "copy": "F5" }""", out var warning);

        warning.Should().NotBeNull();
        warning!.Reason.Should().ContainAll("Pane", "F5", "copy", "showKeybindings");

        // Excluded in Pane (overlapping context)
        bindings.GetGestures(InputContext.Pane, KeyAction.ShowKeybindings).Should().BeEmpty();
        bindings.GetGestures(InputContext.Pane, KeyAction.Copy).Should().BeEmpty();

        // Still active in DriveSelector and all Dialogs!
        bindings.GetGestures(InputContext.DriveSelector, KeyAction.ShowKeybindings).Select(g => g.Format()).Should().Equal("F5");
        bindings.GetGestures(InputContext.DialogButton, KeyAction.ShowKeybindings).Select(g => g.Format()).Should().Equal("F5");
        bindings.GetGestures(InputContext.DialogTextField, KeyAction.ShowKeybindings).Select(g => g.Format()).Should().Equal("F5");
        bindings.GetGestures(InputContext.GoToPath, KeyAction.ShowKeybindings).Select(g => g.Format()).Should().Equal("F5");
    }

    [Fact]
    public void Build_TextFieldEditingKeysAreDiagnosedAndBlockedOnlyInTextFieldContexts()
    {
        var bindings = TestSettings.WithKeybindings("""{ "showKeybindings": "Ctrl+C" }""", out var warning);

        warning.Should().NotBeNull();
        warning!.Reason.Should().ContainAll("Ctrl+C", "showKeybindings", "text editing");

        bindings.GetGestures(InputContext.DialogTextField, KeyAction.ShowKeybindings).Should().BeEmpty();
        bindings.GetGestures(InputContext.GoToPath, KeyAction.ShowKeybindings).Should().BeEmpty();
        bindings.GetGestures(InputContext.Pane, KeyAction.ShowKeybindings).Select(g => g.Format()).Should().Equal("Ctrl+C");
        bindings.GetGestures(InputContext.DialogButton, KeyAction.ShowKeybindings).Select(g => g.Format()).Should().Equal("Ctrl+C");
    }

    [Fact]
    public void IsReservedForTextEditing_CoversEveryNativeTextFieldEditingKeyExceptAccept()
    {
        using var field = new global::Terminal.Gui.Views.TextField();
        foreach (var (key, binding) in field.KeyBindings.GetBindings())
        {
            var physical = KeyGesture.NormalizePhysicalKey(key);
            var gesture = new KeyGesture(physical, key.IsCtrl, key.IsAlt, key.IsShift);
            var isAccept = binding.Commands.Length == 1 && binding.Commands[0] == Command.Accept;

            KeyActionCatalog.IsReservedForTextEditing(gesture)
                .Should().Be(!isAccept, $"native TextField binding {gesture.Format()} ({string.Join(", ", binding.Commands)})");
        }

        // Explicit user binding copy: Ctrl+D wins over inherited showFavorites in Pane and Filter with a warning
        var bindings = TestSettings.WithKeybindings("""{ "copy": "Ctrl+D" }""", out var warning);
        warning.Should().NotBeNull();
        warning!.Reason.Should().ContainAll("Pane", "Filter", "Ctrl+D", "copy", "showFavorites", "--reset-keybindings");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("Ctrl+D");
        bindings.GetGestures(InputContext.Pane, KeyAction.ShowFavorites).Should().BeEmpty();
        bindings.GetGestures(InputContext.Filter, KeyAction.ShowFavorites).Should().BeEmpty();
    }

    [Fact]
    public void Build_LegacyNewFileAltNConfigKeepsNewFileAndReportsConflictWithInheritedSortByName()
    {
        var bindings = TestSettings.WithKeybindings("""{ "newFile": "Alt+N" }""", out var warning);

        warning.Should().NotBeNull();
        warning!.UsedDefaults.Should().BeFalse();
        warning.Reason.Should().ContainAll("Pane", "Alt+N", "newFile", "sortByName", "--reset-keybindings");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFile)!.Value.Format().Should().Be("Alt+N");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByName).Should().BeNull();
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByType)!.Value.Format().Should().Be("Alt+T");
    }

    [Fact]
    public void Build_ExplicitNewFileCtrlNWorksCleanlyWithoutMigrationWarning()
    {
        var bindings = TestSettings.WithKeybindings("""{ "newFile": "Ctrl+N" }""", out var warning);

        warning.Should().BeNull();
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFile)!.Value.Format().Should().Be("Ctrl+N");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByName)!.Value.Format().Should().Be("Alt+N");
    }

    [Fact]
    public void Build_SameKeyAllowedInIndependentContextsWithoutConflict()
    {
        var bindings = TestSettings.WithKeybindings("""
            {
              "open": "F9",
              "driveConfirm": "F9",
              "dialogSubmit": "F9",
              "dialogActivate": "F9",
              "goToPathSubmit": "F9",
              "listClose": "F9"
            }
            """, out var warning);

        warning.Should().BeNull();
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Open)!.Value.Format().Should().Be("F9");
        bindings.GetPrimaryGesture(InputContext.DriveSelector, KeyAction.DriveConfirm)!.Value.Format().Should().Be("F9");
        bindings.GetPrimaryGesture(InputContext.DialogTextField, KeyAction.DialogSubmit)!.Value.Format().Should().Be("F9");
        bindings.GetPrimaryGesture(InputContext.DialogButton, KeyAction.DialogActivate)!.Value.Format().Should().Be("F9");
        bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.GoToPathSubmit)!.Value.Format().Should().Be("F9");
        bindings.GetPrimaryGesture(InputContext.DialogList, KeyAction.ListClose)!.Value.Format().Should().Be("F9");
    }

    [Theory]
    [InlineData("""{ "copy": [] }""", "empty array")]
    [InlineData("""{ "copy": ["Del", "delete"] }""", "Duplicate")]
    [InlineData("""{ "copy": ["F9", "f9"] }""", "Duplicate")]
    [InlineData("""{ "copy": "" }""", "empty")]
    [InlineData("""{ "copy": 123 }""", "must be a string")]
    [InlineData("""{ "copy": [123] }""", "must be strings")]
    [InlineData("""{ "copy": "NotAKey" }""", "Unknown key")]
    [InlineData("""{ "copy": "Ctrl+Ctrl+N" }""", "Duplicate modifier")]
    [InlineData("""{ "unknownCommand": "F9" }""", "Unknown keybinding")]
    public void Build_DiagnosesInvalidActionValueAndLeavesOnlyThatActionUnbound(string json, string expectedSnippet)
    {
        var bindings = TestSettings.WithKeybindings(json, out var warning);

        warning.Should().NotBeNull();
        warning!.UsedDefaults.Should().BeFalse();
        warning.Reason.Should().Contain(expectedSnippet);
        if (json.Contains("\"copy\"", StringComparison.Ordinal))
            bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy).Should().BeNull();
        // Unrelated commands keep their defaults
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Rename)!.Value.Format().Should().Be("F2");
    }

    [Fact]
    public void Build_LegacyInsertBindingIsPreservedWhileOmittedRetreatInheritsShiftUp()
    {
        var bindings = TestSettings.WithKeybindings("""
            {
              "toggleMarkAndAdvance": "Insert"
            }
            """, out var warning);

        warning.Should().BeNull();
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMarkAndAdvance)!.Value.Format().Should().Be("Ins");
        bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMarkAndRetreat)!.Value.Format().Should().Be("Shift+Up");
        ResolveNavigation(bindings, new Key(KeyCode.Insert)).Should().Be(NavigationCommand.ToggleMarkAndAdvance);
        ResolveNavigation(bindings, new Key(KeyCode.CursorDown | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(KeyCode.CursorUp | KeyCode.ShiftMask)).Should().Be(NavigationCommand.ToggleMarkAndRetreat);
    }

    [Fact]
    public void Build_ToggleMarkAndMoveActionsSupportRemappingDisableAndConflicts()
    {
        // Remapping and null disable remove old Shift+Down / Shift+Up triggers
        var custom = TestSettings.WithKeybindings("""
            {
              "toggleMarkAndAdvance": ["Insert", "Alt+Down"],
              "toggleMarkAndRetreat": null
            }
            """, out var customWarning);
        customWarning.Should().BeNull();
        custom.GetGestures(InputContext.Pane, KeyAction.ToggleMarkAndAdvance)
            .Select(g => g.Format()).Should().Equal("Ins", "Alt+Down");
        custom.GetGestures(InputContext.Pane, KeyAction.ToggleMarkAndRetreat).Should().BeEmpty();
        custom.TryGetAction(InputContext.Pane, new Key(KeyCode.CursorDown | KeyCode.ShiftMask), out _).Should().BeFalse();
        custom.TryGetAction(InputContext.Pane, new Key(KeyCode.CursorUp | KeyCode.ShiftMask), out _).Should().BeFalse();

        // Explicit user binding on Shift+Up wins over inherited toggleMarkAndRetreat with a warning
        var inheritedConflict = TestSettings.WithKeybindings("""
            {
              "moveUp": "Shift+Up"
            }
            """, out var inheritedWarning);
        inheritedWarning.Should().NotBeNull();
        inheritedWarning!.Reason.Should().ContainAll("Pane", "Shift+Up", "moveUp", "toggleMarkAndRetreat", "--reset-keybindings");
        inheritedConflict.GetPrimaryGesture(InputContext.Pane, KeyAction.MoveUp)!.Value.Format().Should().Be("Shift+Up");
        inheritedConflict.GetGestures(InputContext.Pane, KeyAction.ToggleMarkAndRetreat).Should().BeEmpty();

        // Explicit conflict between toggleMarkAndAdvance and toggleMarkAndRetreat disables disputed key for both
        var explicitConflict = TestSettings.WithKeybindings("""
            {
              "toggleMarkAndAdvance": "F9",
              "toggleMarkAndRetreat": "F9"
            }
            """, out var explicitWarning);
        explicitWarning.Should().NotBeNull();
        explicitWarning!.Reason.Should().ContainAll("Pane", "F9", "toggleMarkAndAdvance", "toggleMarkAndRetreat");
        explicitConflict.GetGestures(InputContext.Pane, KeyAction.ToggleMarkAndAdvance).Should().BeEmpty();
        explicitConflict.GetGestures(InputContext.Pane, KeyAction.ToggleMarkAndRetreat).Should().BeEmpty();
    }

    [Fact]
    public void Build_CollapseAllSupportsInheritanceRemapArrayNullDisableConflictsAndContextIsolation()
    {
        var defaults = TestSettings.DefaultBindings;
        defaults.GetPrimaryGesture(InputContext.Pane, KeyAction.CollapseAll)!.Value.Format().Should().Be("Shift+Left");
        defaults.GetPrimaryGesture(InputContext.Filter, KeyAction.CollapseAll)!.Value.Format().Should().Be("Shift+Left");
        ResolveNavigation(defaults, new Key(KeyCode.CursorLeft | KeyCode.ShiftMask)).Should().Be(NavigationCommand.CollapseAll);
        ResolveNavigation(defaults, new Key(KeyCode.CursorLeft)).Should().Be(NavigationCommand.Collapse);
        MainWindowInputResolver.Resolve(
            new Key(KeyCode.CursorLeft | KeyCode.ShiftMask),
            defaults,
            AllFileCommands,
            hasCoordinator: true,
            isSelectingDrive: false,
            canSelectDrive: true,
            isFilterActive: true,
            typeToFilter: true).Navigation.Should().Be(NavigationCommand.CollapseAll);

        // Must NOT leak into non-pane contexts (text fields keep Shift+Left selection)
        defaults.TryGetAction(InputContext.DriveSelector, new Key(KeyCode.CursorLeft | KeyCode.ShiftMask), out _).Should().BeFalse();
        defaults.TryGetAction(InputContext.DialogTextField, new Key(KeyCode.CursorLeft | KeyCode.ShiftMask), out _).Should().BeFalse();
        defaults.TryGetAction(InputContext.DialogButton, new Key(KeyCode.CursorLeft | KeyCode.ShiftMask), out _).Should().BeFalse();
        defaults.TryGetAction(InputContext.DialogList, new Key(KeyCode.CursorLeft | KeyCode.ShiftMask), out _).Should().BeFalse();
        defaults.TryGetAction(InputContext.GoToPath, new Key(KeyCode.CursorLeft | KeyCode.ShiftMask), out _).Should().BeFalse();

        // Legacy config omitting collapseAll inherits Shift+Left while preserving collapse
        var legacy = TestSettings.WithKeybindings("""{ "collapse": "Alt+Left" }""", out var legacyWarning);
        legacyWarning.Should().BeNull();
        legacy.GetPrimaryGesture(InputContext.Pane, KeyAction.Collapse)!.Value.Format().Should().Be("Alt+Left");
        legacy.GetPrimaryGesture(InputContext.Pane, KeyAction.CollapseAll)!.Value.Format().Should().Be("Shift+Left");

        // Remapping with array and disabling with null removes old Shift+Left trigger
        var remapped = TestSettings.WithKeybindings("""{ "collapseAll": ["Alt+H", "Ctrl+Shift+Left"] }""", out var remapWarning);
        remapWarning.Should().BeNull();
        remapped.GetGestures(InputContext.Pane, KeyAction.CollapseAll).Select(g => g.Format()).Should().Equal("Alt+H", "Ctrl+Shift+Left");
        remapped.TryGetAction(InputContext.Pane, new Key(KeyCode.CursorLeft | KeyCode.ShiftMask), out _).Should().BeFalse();

        var disabled = TestSettings.WithKeybindings("""{ "collapseAll": null }""", out var disableWarning);
        disableWarning.Should().BeNull();
        disabled.GetGestures(InputContext.Pane, KeyAction.CollapseAll).Should().BeEmpty();
        disabled.TryGetAction(InputContext.Pane, new Key(KeyCode.CursorLeft | KeyCode.ShiftMask), out _).Should().BeFalse();
        disabled.GetPrimaryGesture(InputContext.Pane, KeyAction.Collapse)!.Value.Format().Should().Be("Left");

        // Explicit user binding on Shift+Left wins over inherited collapseAll with a warning
        var conflict = TestSettings.WithKeybindings("""{ "collapse": "Shift+Left" }""", out var conflictWarning);
        conflictWarning.Should().NotBeNull();
        conflictWarning!.Reason.Should().ContainAll("Pane", "Shift+Left", "collapse", "collapseAll", "--reset-keybindings");
        conflict.GetPrimaryGesture(InputContext.Pane, KeyAction.Collapse)!.Value.Format().Should().Be("Shift+Left");
        conflict.GetGestures(InputContext.Pane, KeyAction.CollapseAll).Should().BeEmpty();
    }

    [Fact]
    public void DrivePositionSelection_DoesNotAddCatalogActionsAndRespectsUserDriveSelectorBindingPriority()
    {
        // Positional digits 1..9 are built-in input and not registered in KeyActionCatalog
        KeyActionCatalog.All.Should().NotContain(d => d.Id.Contains("Position", StringComparison.OrdinalIgnoreCase));
        KeyActionCatalog.All.Select(d => d.Id).Should().NotContain(new[] { "drive1", "drive2", "drive3", "drive4", "drive5", "drive6", "drive7", "drive8", "drive9" });

        // Binding a DriveSelector command to "3" takes priority over positional selection
        var boundInSelector = TestSettings.WithKeybindings("""{ "driveNext": "3" }""", out var selectorWarning);
        selectorWarning.Should().BeNull();
        var key3 = new Key(KeyCode.D3) { BaseLayoutKeyCode = KeyCode.D3, AssociatedText = "3" };
        var selectorResolution = MainWindowInputResolver.Resolve(
            key3, boundInSelector, AllFileCommands, hasCoordinator: true, isSelectingDrive: true, canSelectDrive: true);
        selectorResolution.Kind.Should().Be(MainWindowResolutionKind.MoveDriveSelection);
        selectorResolution.DriveDelta.Should().Be(1);

        // Binding "3" in another context (Pane) does not capture "3" inside DriveSelector
        var boundInPane = TestSettings.WithKeybindings("""{ "moveDown": "3" }""", out var paneWarning);
        paneWarning.Should().BeNull();
        var paneResolution = MainWindowInputResolver.Resolve(
            key3, boundInPane, AllFileCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true);
        paneResolution.Navigation.Should().Be(NavigationCommand.Down);
        var unaffectedSelector = MainWindowInputResolver.Resolve(
            key3, boundInPane, AllFileCommands, hasCoordinator: true, isSelectingDrive: true, canSelectDrive: true);
        unaffectedSelector.Kind.Should().Be(MainWindowResolutionKind.SelectDriveByPosition);
        unaffectedSelector.DrivePosition.Should().Be(3);
    }

    [Fact]
    public void Build_FavoritesActionsSupportInheritanceRemapArrayDisableConflictsAndPreserveTextFieldProtection()
    {
        // Legacy config omitting favorites keys inherits defaults cleanly while keeping Alt+D for SortByDate
        var legacy = TestSettings.WithKeybindings("""{ "copy": "F5" }""", out var legacyWarning);
        legacyWarning.Should().BeNull();
        legacy.GetPrimaryGesture(InputContext.Pane, KeyAction.ShowFavorites)!.Value.Format().Should().Be("Ctrl+D");
        legacy.GetPrimaryGesture(InputContext.Pane, KeyAction.AddFavorite)!.Value.Format().Should().Be("Ctrl+Shift+D");
        legacy.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByDate)!.Value.Format().Should().Be("Alt+D");
        legacy.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.OpenFavorite)!.Value.Format().Should().Be("Enter");
        legacy.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.RenameFavorite)!.Value.Format().Should().Be("F2");
        legacy.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.RemoveFavorite)!.Value.Format().Should().Be("Del");

        // Array remapping and null disable remove old triggers
        var custom = TestSettings.WithKeybindings("""
            {
              "showFavorites": ["F4", "Alt+F"],
              "addFavorite": null,
              "renameFavorite": "R",
              "removeFavorite": null
            }
            """, out var customWarning);
        customWarning.Should().BeNull();
        custom.GetGestures(InputContext.Pane, KeyAction.ShowFavorites).Select(g => g.Format()).Should().Equal("F4", "Alt+F");
        custom.GetGestures(InputContext.Pane, KeyAction.AddFavorite).Should().BeEmpty();
        custom.TryGetAction(InputContext.Pane, new KeyGesture(KeyCode.D, Ctrl: true), out _).Should().BeFalse();
        custom.TryGetAction(InputContext.Pane, new KeyGesture(KeyCode.D, Ctrl: true, Shift: true), out _).Should().BeFalse();
        custom.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.RenameFavorite)!.Value.Format().Should().Be("R");
        custom.GetGestures(InputContext.FavoritesList, KeyAction.RemoveFavorite).Should().BeEmpty();
        // Pane F2 and Del remain unaffected
        custom.GetPrimaryGesture(InputContext.Pane, KeyAction.Rename)!.Value.Format().Should().Be("F2");
        custom.GetPrimaryGesture(InputContext.Pane, KeyAction.Recycle)!.Value.Format().Should().Be("Del");

        // Explicit conflict inside FavoritesList disables the disputed gesture for both actions
        var conflict = TestSettings.WithKeybindings("""
            {
              "renameFavorite": "F9",
              "removeFavorite": "F9"
            }
            """, out var conflictWarning);
        conflictWarning.Should().NotBeNull();
        conflictWarning!.Reason.Should().ContainAll("Favorites list", "F9", "renameFavorite", "removeFavorite");
        conflict.GetGestures(InputContext.FavoritesList, KeyAction.RenameFavorite).Should().BeEmpty();
        conflict.GetGestures(InputContext.FavoritesList, KeyAction.RemoveFavorite).Should().BeEmpty();
    }
}

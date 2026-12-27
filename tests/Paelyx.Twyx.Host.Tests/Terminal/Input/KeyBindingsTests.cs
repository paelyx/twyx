using FluentAssertions;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Input;

public class KeyBindingsTests
{
    [Fact]
    public void Default_BindsAllCommands()
    {
        var bindings = CommandKeyBindings.Default;

        bindings.GetGesture(FileCommand.Rename)!.Value.Format().Should().Be("F2");
        bindings.GetGesture(FileCommand.GoToPath)!.Value.Format().Should().Be("Ctrl+L");
        bindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F5");
        bindings.GetGesture(FileCommand.Move)!.Value.Format().Should().Be("F6");
        bindings.GetGesture(FileCommand.NewFolder)!.Value.Format().Should().Be("F7");
        bindings.GetGesture(FileCommand.Recycle)!.Value.Format().Should().Be("Del");
        bindings.GetGesture(FileCommand.DeletePermanently)!.Value.Format().Should().Be("Shift+Del");
        bindings.GetGesture(FileCommand.NewFile)!.Value.Format().Should().Be("Alt+N");
        bindings.GetGesture(FileCommand.CancelOperation)!.Value.Format().Should().Be("Esc");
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

        TerminalApp.HandleMainWindowKeyDown(key, CommandKeyBindings.Default, new HashSet<FileCommand> { FileCommand.GoToPath },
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
    public void TryParse_NormalizesCaseModifierOrderAndSynonyms(string input, string expectedFormatted)
    {
        KeyGesture.TryParse(input, out var gesture, out var error).Should().BeTrue(error);
        gesture.Format().Should().Be(expectedFormatted);
    }

    [Fact]
    public void TryBuild_SupportsOverrideFromF5ToF9AndNullDisable()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["copy"] = "F9",
            ["deletePermanently"] = null
        };

        CommandKeyBindings.TryBuild(overrides, out var bindings, out var error).Should().BeTrue(error);

        bindings!.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F9");
        bindings.GetGesture(FileCommand.DeletePermanently).Should().BeNull();
        bindings.GetGesture(FileCommand.Rename)!.Value.Format().Should().Be("F2");
        bindings.GetGesture(FileCommand.GoToPath)!.Value.Format().Should().Be("Ctrl+L");

        bindings.TryGetCommand(new Key(KeyCode.F9), out var cmd).Should().BeTrue();
        cmd.Should().Be(FileCommand.Copy);
        bindings.TryGetCommand(new Key(KeyCode.F5), out _).Should().BeFalse();
        bindings.TryGetCommand(new Key(KeyCode.Delete | KeyCode.ShiftMask), out _).Should().BeFalse();
    }

    [Fact]
    public void TryGetCommand_MatchesPhysicalLetterAcrossLayoutsAndRequiresExactModifiers()
    {
        var bindings = CommandKeyBindings.Default;

        // Russian layout Alt+Т (physical Alt+N) with lowercase BaseLayoutKeyCode 'n'
        var ruAltN = new Key((KeyCode)'т' | KeyCode.AltMask) { BaseLayoutKeyCode = (KeyCode)'n' };
        bindings.TryGetCommand(ruAltN, out var cmd).Should().BeTrue();
        cmd.Should().Be(FileCommand.NewFile);

        // Ctrl+N and extra modifiers must not trigger NewFile
        bindings.TryGetCommand(new Key(KeyCode.N | KeyCode.CtrlMask), out _).Should().BeFalse();
        bindings.TryGetCommand(new Key(KeyCode.N | KeyCode.AltMask | KeyCode.ShiftMask), out _).Should().BeFalse();
        bindings.TryGetCommand(new Key(KeyCode.N | KeyCode.AltMask | KeyCode.CtrlMask), out _).Should().BeFalse();

        // Wrong modifiers must never match irreversible command
        bindings.TryGetCommand(new Key(KeyCode.Delete | KeyCode.CtrlMask), out _).Should().BeFalse();
        bindings.TryGetCommand(new Key(KeyCode.Delete | KeyCode.ShiftMask | KeyCode.CtrlMask), out _).Should().BeFalse();
        bindings.TryGetCommand(new Key(KeyCode.Delete | KeyCode.ShiftMask), out var perm).Should().BeTrue();
        perm.Should().Be(FileCommand.DeletePermanently);
    }

    [Theory]
    [InlineData("unknownCommand", "F9")]
    [InlineData("copy", "")]
    [InlineData("copy", "   ")]
    [InlineData("copy", "Ctrl+")]
    [InlineData("copy", "Ctrl+Ctrl+N")]
    [InlineData("copy", "NotAKey")]
    [InlineData("copy", "Tab")]
    [InlineData("copy", "Enter")]
    [InlineData("copy", "Up")]
    [InlineData("copy", "Ctrl+Up")]
    [InlineData("copy", "Backspace")]
    public void TryBuild_RejectsInvalidOrReservedKeybindings(string command, string value)
    {
        var overrides = new Dictionary<string, string?> { [command] = value };

        CommandKeyBindings.TryBuild(overrides, out var bindings, out var error).Should().BeFalse();
        bindings.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryBuild_RejectsNormalizedConflicts()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["copy"] = "shift+delete" // conflicts with default deletePermanently = Shift+Del
        };

        CommandKeyBindings.TryBuild(overrides, out _, out var error).Should().BeFalse();
        error.Should().Contain("Shift+Del");
    }

    [Fact]
    public void TryBuild_SupportsRebindingNewFolderToF8AndPreservesLegacyUserBindingOnF7()
    {
        var rebind = new Dictionary<string, string?> { ["newFolder"] = "F8" };
        CommandKeyBindings.TryBuild(rebind, out var rebound, out var err, out var warn).Should().BeTrue(err);
        warn.Should().BeNull();
        rebound!.GetGesture(FileCommand.NewFolder)!.Value.Format().Should().Be("F8");
        rebound.TryGetCommand(new Key(KeyCode.F8), out var cmd).Should().BeTrue();
        cmd.Should().Be(FileCommand.NewFolder);
        rebound.TryGetCommand(new Key(KeyCode.F7), out _).Should().BeFalse();

        // Older config omits newFolder and already assigned F7 to copy -> keep copy=F7, leave NewFolder unbound, emit warning!
        var legacy = new Dictionary<string, string?> { ["copy"] = "F7" };
        CommandKeyBindings.TryBuild(legacy, out var migrated, out var migErr, out var migWarn).Should().BeTrue(migErr);
        migWarn.Should().NotBeNullOrWhiteSpace();
        migrated!.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F7");
        migrated.GetGesture(FileCommand.NewFolder).Should().BeNull();
    }

    [Theory]
    [InlineData("Ctrl+N")]
    [InlineData("Ctrl+T")]
    [InlineData("Ctrl+D")]
    [InlineData("Ctrl+S")]
    [InlineData("Ctrl+Q")]
    [InlineData("Ctrl+R")]
    [InlineData("Alt+1")]
    [InlineData("Alt+2")]
    public void TryBuild_LeavesCommandUnboundOnReservedShortcutsWithWarningAndRejectsInStrict(string shortcut)
    {
        var overrides = new Dictionary<string, string?> { ["copy"] = shortcut };

        CommandKeyBindings.TryBuild(overrides, out var bindings, out var error, out var warning).Should().BeTrue(error);
        warning.Should().NotBeNullOrWhiteSpace().And.Contain(shortcut).And.Contain("copy");
        bindings!.GetGesture(FileCommand.Copy).Should().BeNull();
        bindings.GetGesture(FileCommand.NewFile)!.Value.Format().Should().Be("Alt+N");

        CommandKeyBindings.TryBuildStrict(overrides, out var strictBindings, out var strictError).Should().BeFalse();
        strictBindings.Should().BeNull();
        strictError.Should().Contain(shortcut);
    }

    [Theory]
    [InlineData("Alt+T")]
    [InlineData("Alt+D")]
    [InlineData("Alt+S")]
    [InlineData("Q")]
    public void TryBuild_AllowsFormerSortAndQuitShortcutsWithoutWarning(string shortcut)
    {
        var overrides = new Dictionary<string, string?> { ["copy"] = shortcut };

        CommandKeyBindings.TryBuild(overrides, out var bindings, out var error, out var warning).Should().BeTrue(error);
        warning.Should().BeNull();
        bindings!.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be(shortcut);
    }

    [Fact]
    public void TryBuild_MigratesLegacyNewFileCtrlNToAltNAndHandlesConflicts()
    {
        var legacy = new Dictionary<string, string?> { ["newFile"] = "ctrl+n" };
        CommandKeyBindings.TryBuild(legacy, out var migrated, out var err, out var warn).Should().BeTrue(err);
        warn.Should().NotBeNullOrWhiteSpace().And.Contain("Ctrl+N").And.Contain("Alt+N").And.Contain("newFile");
        migrated!.GetGesture(FileCommand.NewFile)!.Value.Format().Should().Be("Alt+N");

        // Conflict when another command explicitly occupies Alt+N (both dict orderings)
        foreach (var conflict in new[]
        {
            new Dictionary<string, string?> { ["newFile"] = "Ctrl+N", ["copy"] = "Alt+N" },
            new Dictionary<string, string?> { ["copy"] = "Alt+N", ["newFile"] = "Ctrl+N" }
        })
        {
            CommandKeyBindings.TryBuild(conflict, out var resolved, out var cErr, out var cWarn).Should().BeTrue(cErr);
            cWarn.Should().NotBeNullOrWhiteSpace().And.Contain("Alt+N").And.Contain("copy").And.Contain("newFile");
            resolved!.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("Alt+N");
            resolved.GetGesture(FileCommand.NewFile).Should().BeNull();
        }

        // Omitted newFile when another command occupies Alt+N
        var omitted = new Dictionary<string, string?> { ["copy"] = "Alt+N" };
        CommandKeyBindings.TryBuild(omitted, out var omResolved, out var oErr, out var oWarn).Should().BeTrue(oErr);
        oWarn.Should().NotBeNullOrWhiteSpace().And.Contain("Alt+N").And.Contain("copy").And.Contain("newFile");
        omResolved!.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("Alt+N");
        omResolved.GetGesture(FileCommand.NewFile).Should().BeNull();

        // Embedded defaults must reject legacy newFile: Ctrl+N
        CommandKeyBindings.TryBuildStrict(legacy, out var strictBindings, out var strictErr).Should().BeFalse();
        strictBindings.Should().BeNull();
        strictErr.Should().Contain("Ctrl+N");
    }
}

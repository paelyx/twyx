using FluentAssertions;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Input;

public class KeyBindingsTests
{
    [Fact]
    public void Default_BindsAllSevenCommands()
    {
        var bindings = CommandKeyBindings.Default;

        bindings.GetGesture(FileCommand.Rename)!.Value.Format().Should().Be("F2");
        bindings.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be("F5");
        bindings.GetGesture(FileCommand.Move)!.Value.Format().Should().Be("F6");
        bindings.GetGesture(FileCommand.NewFolder)!.Value.Format().Should().Be("F7");
        bindings.GetGesture(FileCommand.Recycle)!.Value.Format().Should().Be("Del");
        bindings.GetGesture(FileCommand.DeletePermanently)!.Value.Format().Should().Be("Shift+Del");
        bindings.GetGesture(FileCommand.NewFile)!.Value.Format().Should().Be("Ctrl+N");
        bindings.GetGesture(FileCommand.CancelOperation)!.Value.Format().Should().Be("Esc");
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

        bindings.TryGetCommand(new Key(KeyCode.F9), out var cmd).Should().BeTrue();
        cmd.Should().Be(FileCommand.Copy);
        bindings.TryGetCommand(new Key(KeyCode.F5), out _).Should().BeFalse();
        bindings.TryGetCommand(new Key(KeyCode.Delete | KeyCode.ShiftMask), out _).Should().BeFalse();
    }

    [Fact]
    public void TryGetCommand_MatchesPhysicalLetterAcrossLayoutsAndRequiresExactModifiers()
    {
        var bindings = CommandKeyBindings.Default;

        // Russian layout Ctrl+Т (physical Ctrl+N) with lowercase BaseLayoutKeyCode 'n'
        var ruCtrlN = new Key((KeyCode)'т' | KeyCode.CtrlMask) { BaseLayoutKeyCode = (KeyCode)'n' };
        bindings.TryGetCommand(ruCtrlN, out var cmd).Should().BeTrue();
        cmd.Should().Be(FileCommand.NewFile);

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
    [InlineData("copy", "Q")]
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
    [InlineData("Alt+N")]
    [InlineData("Alt+T")]
    [InlineData("Alt+D")]
    [InlineData("Alt+S")]
    public void TryBuild_PreservesExplicitUserBindingOnSortShortcutWithWarningAndRejectsInStrict(string shortcut)
    {
        var overrides = new Dictionary<string, string?> { ["copy"] = shortcut };

        CommandKeyBindings.TryBuild(overrides, out var bindings, out var error, out var warning).Should().BeTrue(error);
        warning.Should().NotBeNullOrWhiteSpace().And.Contain(shortcut).And.Contain("copy");
        bindings!.GetGesture(FileCommand.Copy)!.Value.Format().Should().Be(shortcut);

        CommandKeyBindings.TryBuildStrict(overrides, out var strictBindings, out var strictError).Should().BeFalse();
        strictBindings.Should().BeNull();
        strictError.Should().Contain(shortcut);
    }
}

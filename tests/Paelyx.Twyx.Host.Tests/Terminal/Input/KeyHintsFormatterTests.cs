using FluentAssertions;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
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
        FileCommand.NewFile
    ];

    [Fact]
    public void Format_ShowsFullLabelsOnWideWindowAndCompactFolderFileOn80Columns()
    {
        var wide = KeyHintsFormatter.Format(CommandKeyBindings.Default, AllBarCommands, 120);
        wide.Should().Be(" F2 Rename   F5 Copy   F6 Move   F7 New folder   Del Recycle   Shift+Del Delete   Ctrl+N New file");

        var compact80 = KeyHintsFormatter.Format(CommandKeyBindings.Default, AllBarCommands, 80);
        compact80.Should().Be(" F2 Rename F5 Copy F6 Move F7 Folder Del Recycle Shift+Del Delete Ctrl+N File");
        TerminalText.MeasureColumns(compact80).Should().BeLessThanOrEqualTo(80);
    }

    [Fact]
    public void Format_ReflectsCustomBindingsAndOmitsDisabledOrUnavailableCommands()
    {
        CommandKeyBindings.TryBuild(
            new Dictionary<string, string?> { ["copy"] = "F9", ["newFolder"] = "F8", ["deletePermanently"] = null },
            out var bindings,
            out _).Should().BeTrue();

        var available = new HashSet<FileCommand>
        {
            FileCommand.Rename,
            FileCommand.Copy,
            FileCommand.NewFolder,
            FileCommand.DeletePermanently
        };
        var line = KeyHintsFormatter.Format(bindings!, available, 80);

        line.Should().Be(" F2 Rename   F9 Copy   F8 New folder");
    }

    [Fact]
    public void Format_ShortensLabelsThenDropsWholeHintsWithoutCuttingModifiers()
    {
        var narrow = KeyHintsFormatter.Format(CommandKeyBindings.Default, AllBarCommands, 64);
        TerminalText.MeasureColumns(narrow).Should().BeLessThanOrEqualTo(64);
        narrow.Should().Contain("Shift+Del");

        var veryNarrow = KeyHintsFormatter.Format(CommandKeyBindings.Default, AllBarCommands, 25);
        TerminalText.MeasureColumns(veryNarrow).Should().BeLessThanOrEqualTo(25);
        veryNarrow.Should().NotContain("Shift+");
        veryNarrow.Should().StartWith(" F2 ");
    }
}

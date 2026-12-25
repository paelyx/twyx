using FluentAssertions;
using Paelyx.Twyx.Terminal;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

public class KeyHintsFormatterTests
{
    private static readonly HashSet<FileCommand> AllBarCommands =
    [
        FileCommand.Rename,
        FileCommand.Copy,
        FileCommand.Move,
        FileCommand.Recycle,
        FileCommand.DeletePermanently,
        FileCommand.NewFile
    ];

    [Fact]
    public void Format_ShowsDefaultBarOnWideWindow()
    {
        var line = KeyHintsFormatter.Format(CommandKeyBindings.Default, AllBarCommands, 100);

        line.Should().Be(" F2 Rename   F5 Copy   F6 Move   Del Recycle   Shift+Del Delete   Ctrl+N New");
    }

    [Fact]
    public void Format_ReflectsCustomBindingsAndOmitsDisabledOrUnavailableCommands()
    {
        CommandKeyBindings.TryBuild(
            new Dictionary<string, string?> { ["copy"] = "F9", ["deletePermanently"] = null },
            out var bindings,
            out _).Should().BeTrue();

        var available = new HashSet<FileCommand> { FileCommand.Rename, FileCommand.Copy, FileCommand.DeletePermanently };
        var line = KeyHintsFormatter.Format(bindings!, available, 80);

        line.Should().Be(" F2 Rename   F9 Copy");
    }

    [Fact]
    public void Format_ShortensLabelsThenDropsWholeHintsWithoutCuttingModifiers()
    {
        var narrow = KeyHintsFormatter.Format(CommandKeyBindings.Default, AllBarCommands, 56);
        TerminalText.MeasureColumns(narrow).Should().BeLessThanOrEqualTo(56);
        narrow.Should().Contain("Shift+Del");

        var veryNarrow = KeyHintsFormatter.Format(CommandKeyBindings.Default, AllBarCommands, 25);
        TerminalText.MeasureColumns(veryNarrow).Should().BeLessThanOrEqualTo(25);
        veryNarrow.Should().NotContain("Shift+");
        veryNarrow.Should().StartWith(" F2 ");
    }
}

using FluentAssertions;
using Paelyx.Twyx.Terminal.Rendering;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class TerminalTextTests
{
    [Theory]
    [InlineData("folder", 0, "", "")]
    [InlineData("folder", 1, "…", "…")]
    [InlineData("folder", 4, "fol…", "…der")]
    [InlineData("folder", 6, "folder", "folder")]
    [InlineData(" foo~", 3, " f…", "…o~")]
    [InlineData("e\u0301abc", 2, "e\u0301…", "…c")]
    [InlineData("abc文字", 3, "ab…", "…字")]
    public void Clip_PreservesWholeGraphemesAtEitherEnd(string text, int width, string prefix, string suffix)
    {
        TerminalText.Clip(text, width).Should().Be(prefix);
        TerminalText.Clip(text, width, keepEnd: true).Should().Be(suffix);
    }
}

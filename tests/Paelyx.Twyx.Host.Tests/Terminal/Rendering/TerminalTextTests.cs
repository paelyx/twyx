using FluentAssertions;
using Paelyx.Twyx.Terminal.Rendering;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class TerminalTextTests
{
    [Fact]
    public void Clip_EscapesOnlyUnpairedSurrogatesBeforeMeasuring()
    {
        const string text = "\uDC00🚀\uD800";
        TerminalText.Clip(text, 20).Should().Be("<U+DC00>🚀<U+D800>");
        TerminalText.Clip(text, 9).Should().Be("<U+DC00>…");
        TerminalText.Clip(text, 9, keepEnd: true).Should().Be("…<U+D800>");
        TerminalText.Wrap(text, 20).Should().Equal("<U+DC00>🚀<U+D800>");
    }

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

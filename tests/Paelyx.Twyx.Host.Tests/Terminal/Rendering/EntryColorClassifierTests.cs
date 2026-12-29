using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.Drawing;
using Xunit;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class EntryColorClassifierTests
{
    private static readonly Color Background = new(0x18, 0x16, 0x16);

    [Theory]
    [InlineData("src", true, nameof(EntryColorCategory.Directory))]
    [InlineData(".github", true, nameof(EntryColorCategory.Directory))]
    [InlineData("build.zip", true, nameof(EntryColorCategory.Directory))]
    [InlineData("Program.cs", false, nameof(EntryColorCategory.Source))]
    [InlineData("app.test.CS", false, nameof(EntryColorCategory.Source))]
    [InlineData("App.csproj", false, nameof(EntryColorCategory.Source))]
    [InlineData("App.CsProj", false, nameof(EntryColorCategory.Source))]
    [InlineData("Twyx.sln", false, nameof(EntryColorCategory.Source))]
    [InlineData("Twyx.SLN", false, nameof(EntryColorCategory.Source))]
    [InlineData("Twyx.slnx", false, nameof(EntryColorCategory.Source))]
    [InlineData("Twyx.SLNX", false, nameof(EntryColorCategory.Source))]
    [InlineData("settings.json", false, nameof(EntryColorCategory.Configuration))]
    [InlineData("SETTINGS.JSON", false, nameof(EntryColorCategory.Configuration))]
    [InlineData("config.yaml", false, nameof(EntryColorCategory.Configuration))]
    [InlineData("config.YAML", false, nameof(EntryColorCategory.Configuration))]
    [InlineData("ci.yml", false, nameof(EntryColorCategory.Configuration))]
    [InlineData("ci.YML", false, nameof(EntryColorCategory.Configuration))]
    [InlineData(".editorconfig", false, nameof(EntryColorCategory.Configuration))]
    [InlineData(".EditorConfig", false, nameof(EntryColorCategory.Configuration))]
    [InlineData(".gitignore", false, nameof(EntryColorCategory.Configuration))]
    [InlineData(".GITIGNORE", false, nameof(EntryColorCategory.Configuration))]
    [InlineData("twyx.exe", false, nameof(EntryColorCategory.Executable))]
    [InlineData("TWYX.EXE", false, nameof(EntryColorCategory.Executable))]
    [InlineData("run.ps1", false, nameof(EntryColorCategory.Executable))]
    [InlineData("Run.Ps1", false, nameof(EntryColorCategory.Executable))]
    [InlineData("build.cmd", false, nameof(EntryColorCategory.Executable))]
    [InlineData("BUILD.CMD", false, nameof(EntryColorCategory.Executable))]
    [InlineData("setup.bat", false, nameof(EntryColorCategory.Executable))]
    [InlineData("SETUP.BAT", false, nameof(EntryColorCategory.Executable))]
    [InlineData("build.zip", false, nameof(EntryColorCategory.Archive))]
    [InlineData("BUILD.ZIP", false, nameof(EntryColorCategory.Archive))]
    [InlineData("backup.7z", false, nameof(EntryColorCategory.Archive))]
    [InlineData("backup.7Z", false, nameof(EntryColorCategory.Archive))]
    [InlineData("pack.rar", false, nameof(EntryColorCategory.Archive))]
    [InlineData("PACK.RAR", false, nameof(EntryColorCategory.Archive))]
    [InlineData("logo.png", false, nameof(EntryColorCategory.Media))]
    [InlineData("LOGO.PNG", false, nameof(EntryColorCategory.Media))]
    [InlineData("photo.jpg", false, nameof(EntryColorCategory.Media))]
    [InlineData("PHOTO.JPG", false, nameof(EntryColorCategory.Media))]
    [InlineData("track.mp3", false, nameof(EntryColorCategory.Media))]
    [InlineData("TRACK.MP3", false, nameof(EntryColorCategory.Media))]
    [InlineData("clip.mp4", false, nameof(EntryColorCategory.Media))]
    [InlineData("CLIP.MP4", false, nameof(EntryColorCategory.Media))]
    [InlineData("README", false, nameof(EntryColorCategory.Default))]
    [InlineData("name.", false, nameof(EntryColorCategory.Default))]
    [InlineData("notes.txt", false, nameof(EntryColorCategory.Default))]
    [InlineData("report.docx", false, nameof(EntryColorCategory.Default))]
    [InlineData("manual.pdf", false, nameof(EntryColorCategory.Default))]
    [InlineData("data.unknown", false, nameof(EntryColorCategory.Default))]
    [InlineData(".env", false, nameof(EntryColorCategory.Default))]
    [InlineData("archive.tar.gz", false, nameof(EntryColorCategory.Default))]
    public void GetCategory_ClassifiesDirectoriesExactConfigNamesAndLastExtensionsCaseInsensitively(
        string name,
        bool isDirectory,
        string expectedCategory)
    {
        var entry = new DirectoryEntry(name, isDirectory);

        EntryColorClassifier.GetCategory(entry).Should().Be(Enum.Parse<EntryColorCategory>(expectedCategory));
    }

    [Theory]
    [InlineData(".github", true, false, true)]
    [InlineData("hidden", true, true, true)]
    [InlineData(".github", true, true, true)]
    [InlineData("src", true, false, false)]
    [InlineData(".gitignore", false, false, true)]
    [InlineData("secret.cs", false, true, true)]
    [InlineData(".gitignore", false, true, true)]
    [InlineData("Program.cs", false, false, false)]
    public void IsHiddenName_DetectsLeadingDotAndHiddenAttribute(
        string name,
        bool isDirectory,
        bool isHidden,
        bool expected)
    {
        var entry = new DirectoryEntry(name, isDirectory, IsHidden: isHidden);

        EntryColorClassifier.IsHiddenName(entry).Should().Be(expected);
    }

    [Fact]
    public void TerminalTheme_HintsAndDriveLabelsFollowThePaneBackground()
    {
        var background = new Color(0x20, 0x24, 0x28);
        var theme = TerminalTheme.Default with { Text = TerminalTheme.Default.Text with { Background = background } };

        theme.HintKey.Background.Should().Be(background);
        theme.HintLabel.Background.Should().Be(background);
        theme.ActiveDrive.Foreground.Should().Be(background);
        theme.InactiveDrive.Foreground.Should().Be(background);
    }

    [Fact]
    public void TerminalTheme_DimsHiddenEntriesOnceBy85PercentAndKeepsColumnsAndServiceTextSeparate()
    {
        var theme = TerminalTheme.Default;

        theme.Frame.Should().Be(new Attribute(new Color(0x4B, 0x47, 0x45), Background));
        theme.HintKey.Should().Be(new Attribute(new Color(0xE5, 0xD5, 0x9A), Background));
        theme.HintLabel.Should().Be(new Attribute(new Color(0xAD, 0xA7, 0x9D), Background));
        theme.ActiveDrive.Should().Be(new Attribute(Background, new Color(0xF4, 0xE3, 0xA1)));
        theme.InactiveDrive.Should().Be(new Attribute(Background, new Color(0x8F, 0x82, 0x60)));
        theme.Title.Should().Be(new Attribute(new Color(0xC8, 0xBD, 0xA9), Background));
        theme.Text.Should().Be(new Attribute(new Color(0xDC, 0xD6, 0xC9), Background));
        theme.DefaultName.Should().Be(new Attribute(new Color(0xE0, 0xDD, 0xD5), Background));
        theme.Type.Should().Be(new Attribute(new Color(0x9A, 0x94, 0x8C), Background));
        theme.Date.Should().Be(new Attribute(new Color(0xB0, 0xAB, 0xA2), Background));
        theme.Size.Should().Be(new Attribute(new Color(0xC6, 0xC1, 0xB8), Background));

        // Directory #D6C990 -> 85% rounded = (182, 171, 122) = #B6AB7A
        var expectedHiddenDir = new Attribute(new Color(0xB6, 0xAB, 0x7A), Background);
        theme.GetEntryAttribute(new DirectoryEntry(".github", IsDirectory: true, IsHidden: false)).Should().Be(expectedHiddenDir);
        theme.GetEntryAttribute(new DirectoryEntry("hidden", IsDirectory: true, IsHidden: true)).Should().Be(expectedHiddenDir);
        theme.GetEntryAttribute(new DirectoryEntry(".github", IsDirectory: true, IsHidden: true)).Should().Be(expectedHiddenDir);

        // Configuration #A3BBD8 -> 85% rounded = (139, 159, 184) = #8B9FB8
        var expectedHiddenConfig = new Attribute(new Color(0x8B, 0x9F, 0xB8), Background);
        theme.GetEntryAttribute(new DirectoryEntry(".gitignore", IsDirectory: false, IsHidden: false)).Should().Be(expectedHiddenConfig);
        theme.GetEntryAttribute(new DirectoryEntry("settings.json", IsDirectory: false, IsHidden: true)).Should().Be(expectedHiddenConfig);
        theme.GetEntryAttribute(new DirectoryEntry(".gitignore", IsDirectory: false, IsHidden: true)).Should().Be(expectedHiddenConfig);
    }

    [Fact]
    public void TerminalTheme_DimsOverriddenColorAndPreservesOtherColors()
    {
        var custom = ColorPalette.Default with { Directory = new(0x80, 0xC8, 0xFF) };
        var theme = TerminalTheme.FromPalette(custom);

        // #80C8FF -> 85% rounded = (109, 170, 217) = #6DAAD9
        var expectedNormalDir = new Attribute(new Color(0x80, 0xC8, 0xFF), Background);
        var expectedHiddenDir = new Attribute(new Color(0x6D, 0xAA, 0xD9), Background);

        theme.GetEntryAttribute(new DirectoryEntry("src", IsDirectory: true)).Should().Be(expectedNormalDir);
        theme.GetEntryAttribute(new DirectoryEntry(".github", IsDirectory: true)).Should().Be(expectedHiddenDir);
        theme.GetEntryAttribute(new DirectoryEntry("hidden", IsDirectory: true, IsHidden: true)).Should().Be(expectedHiddenDir);
        theme.GetEntryAttribute(new DirectoryEntry(".github", IsDirectory: true, IsHidden: true)).Should().Be(expectedHiddenDir);

        theme.Source.Should().Be(TerminalTheme.Default.Source);
        theme.Type.Should().Be(TerminalTheme.Default.Type);
        theme.Date.Should().Be(TerminalTheme.Default.Date);
        theme.Size.Should().Be(TerminalTheme.Default.Size);
    }

    [Fact]
    public void RgbColor_DimPercentAcceptsBothEndpoints()
    {
        var color = new RgbColor(255, 100, 1);
        color.DimPercent(0).Should().Be(new RgbColor(0, 0, 0));
        color.DimPercent(100).Should().Be(color);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    [InlineData(int.MaxValue)]
    public void RgbColor_DimPercentRejectsOutOfRangeValues(int percent)
    {
        FluentActions.Invoking(() => new RgbColor(255, 100, 1).DimPercent(percent))
            .Should().Throw<ArgumentOutOfRangeException>().WithParameterName("percent");
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0, 0)]
    [InlineData(10, 20, 30, 9, 17, 26)]
    [InlineData(255, 200, 128, 217, 170, 109)]
    public void RgbColor_DimPercent85RoundsEachChannelToNearestInteger(
        byte r, byte g, byte b, byte expectedR, byte expectedG, byte expectedB)
    {
        new RgbColor(r, g, b).DimPercent(85).Should().Be(new RgbColor(expectedR, expectedG, expectedB));
    }
}

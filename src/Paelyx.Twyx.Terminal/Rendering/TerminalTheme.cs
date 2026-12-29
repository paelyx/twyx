using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.Drawing;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed record TerminalTheme(
    Attribute Text,
    Attribute Frame,
    Attribute Title,
    Attribute Cursor,
    Attribute Directory,
    Attribute Source,
    Attribute Configuration,
    Attribute Executable,
    Attribute Archive,
    Attribute Media,
    Attribute DefaultName,
    Attribute HiddenDirectory,
    Attribute HiddenSource,
    Attribute HiddenConfiguration,
    Attribute HiddenExecutable,
    Attribute HiddenArchive,
    Attribute HiddenMedia,
    Attribute HiddenDefaultName,
    Attribute Type,
    Attribute Date,
    Attribute Size)
{
    private const int HiddenDimPercent = 85;
    private const int ContextDimPercent = 55;
    private static readonly Color BackgroundColor = new(0x18, 0x16, 0x16);
    private static readonly Attribute DefaultText = new(new Color(0xDC, 0xD6, 0xC9), BackgroundColor);
    private static readonly Attribute DefaultFrame = new(new Color(0x4B, 0x47, 0x45), BackgroundColor);
    private static readonly Attribute DefaultTitle = new(new Color(0xC8, 0xBD, 0xA9), BackgroundColor);
    private static readonly Attribute DefaultCursor = new(new Color(0x10, 0x13, 0x1A), new Color(0xF4, 0xE3, 0xA1));

    public Attribute HintKey => new(new Color(0xE5, 0xD5, 0x9A), Text.Background);
    public Attribute HintLabel => new(new Color(0xAD, 0xA7, 0x9D), Text.Background);
    public Attribute ContextText => new(new Color(0x6E, 0x6A, 0x63), Text.Background);
    public Attribute ContextDirectory => new(new Color(
        (byte)((Directory.Foreground.R * ContextDimPercent + 50) / 100),
        (byte)((Directory.Foreground.G * ContextDimPercent + 50) / 100),
        (byte)((Directory.Foreground.B * ContextDimPercent + 50) / 100)), Text.Background);
    public Attribute ActiveDrive => new(Text.Background, Cursor.Background);
    public Attribute InactiveDrive => new(Text.Background, new Color(0x8F, 0x82, 0x60));

    public Attribute Accent => new(Cursor.Background, Text.Background);

    // PaneOutput translates this style pair to a cursor-colored overline and underline.
    public Attribute DriveFrame => new(Text.Foreground, Text.Background, TextStyle.Bold | TextStyle.Underline);

    public static TerminalTheme Default { get; } = FromPalette(ColorPalette.Default);

    public static TerminalTheme FromPalette(ColorPalette palette) => new(
        Text: DefaultText,
        Frame: DefaultFrame,
        Title: DefaultTitle,
        Cursor: DefaultCursor,
        Directory: CreateAttribute(palette.Directory),
        Source: CreateAttribute(palette.Source),
        Configuration: CreateAttribute(palette.Configuration),
        Executable: CreateAttribute(palette.Executable),
        Archive: CreateAttribute(palette.Archive),
        Media: CreateAttribute(palette.Media),
        DefaultName: CreateAttribute(palette.DefaultName),
        HiddenDirectory: CreateHiddenAttribute(palette.Directory),
        HiddenSource: CreateHiddenAttribute(palette.Source),
        HiddenConfiguration: CreateHiddenAttribute(palette.Configuration),
        HiddenExecutable: CreateHiddenAttribute(palette.Executable),
        HiddenArchive: CreateHiddenAttribute(palette.Archive),
        HiddenMedia: CreateHiddenAttribute(palette.Media),
        HiddenDefaultName: CreateHiddenAttribute(palette.DefaultName),
        Type: CreateAttribute(palette.Type),
        Date: CreateAttribute(palette.Date),
        Size: CreateAttribute(palette.Size));

    public Attribute GetEntryAttribute(DirectoryEntry entry) =>
        GetEntryAttribute(EntryColorClassifier.GetCategory(entry), EntryColorClassifier.IsHiddenName(entry));

    public Attribute GetEntryAttribute(EntryColorCategory category, bool hidden) =>
        hidden
            ? category switch
            {
                EntryColorCategory.Directory => HiddenDirectory,
                EntryColorCategory.Source => HiddenSource,
                EntryColorCategory.Configuration => HiddenConfiguration,
                EntryColorCategory.Executable => HiddenExecutable,
                EntryColorCategory.Archive => HiddenArchive,
                EntryColorCategory.Media => HiddenMedia,
                _ => HiddenDefaultName
            }
            : category switch
            {
                EntryColorCategory.Directory => Directory,
                EntryColorCategory.Source => Source,
                EntryColorCategory.Configuration => Configuration,
                EntryColorCategory.Executable => Executable,
                EntryColorCategory.Archive => Archive,
                EntryColorCategory.Media => Media,
                _ => DefaultName
            };

    private static Attribute CreateAttribute(RgbColor color) =>
        new(color.ToTerminalColor(), BackgroundColor);

    private static Attribute CreateHiddenAttribute(RgbColor color) =>
        new(color.DimPercent(HiddenDimPercent).ToTerminalColor(), BackgroundColor);
}

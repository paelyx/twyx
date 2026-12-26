namespace Paelyx.Twyx.Terminal.Settings;

public sealed record ColorPalette(
    RgbColor Directory,
    RgbColor Source,
    RgbColor Configuration,
    RgbColor Executable,
    RgbColor Archive,
    RgbColor Media,
    RgbColor DefaultName,
    RgbColor Type,
    RgbColor Date,
    RgbColor Size)
{
    public static ColorPalette Default { get; } = new(
        Directory: new(0xD6, 0xC9, 0x90),
        Source: new(0xA6, 0xBF, 0xA1),
        Configuration: new(0xA3, 0xBB, 0xD8),
        Executable: new(0xE9, 0xBF, 0x83),
        Archive: new(0xD5, 0x9B, 0x98),
        Media: new(0xBD, 0xA6, 0xD6),
        DefaultName: new(0xE0, 0xE0, 0xE8),
        Type: new(0x92, 0x96, 0xA6),
        Date: new(0xA8, 0xAC, 0xBC),
        Size: new(0xBE, 0xC2, 0xD0));
}

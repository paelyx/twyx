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
        Media: new(0xDD, 0xAF, 0xA6),
        DefaultName: new(0xE0, 0xDD, 0xD5),
        Type: new(0x9A, 0x94, 0x8C),
        Date: new(0xB0, 0xAB, 0xA2),
        Size: new(0xC6, 0xC1, 0xB8));
}

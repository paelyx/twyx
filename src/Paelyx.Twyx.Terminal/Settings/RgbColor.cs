using System.Globalization;
using Terminal.Gui.Drawing;

namespace Paelyx.Twyx.Terminal.Settings;

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static bool TryParse(string? value, out RgbColor color)
    {
        if (value is null || value.Length != 7 || value[0] != '#')
        {
            color = default;
            return false;
        }

        var hex = value.AsSpan(1);
        foreach (var ch in hex)
        {
            if (!char.IsAsciiHexDigit(ch))
            {
                color = default;
                return false;
            }
        }

        color = new RgbColor(
            byte.Parse(hex[..2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
            byte.Parse(hex[2..4], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
            byte.Parse(hex[4..6], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
        return true;
    }

    public RgbColor DimPercent(int percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        return new(
            ScaleChannel(R, percent),
            ScaleChannel(G, percent),
            ScaleChannel(B, percent));
    }

    public string ToHex() => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");

    internal Color ToTerminalColor() => new(R, G, B);

    private static byte ScaleChannel(byte channel, int percent) =>
        (byte)((channel * percent + 50) / 100);
}

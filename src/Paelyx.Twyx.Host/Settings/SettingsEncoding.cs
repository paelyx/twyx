using System.Text;

namespace Paelyx.Twyx.Host.Settings;

internal static class SettingsEncoding
{
    // UTF-32 LE and UTF-16 LE share the first two bytes.
    private static readonly Encoding[] WithPreamble =
    [
        new UTF32Encoding(false, true, true),
        new UTF32Encoding(true, true, true),
        new UnicodeEncoding(false, true, true),
        new UnicodeEncoding(true, true, true),
        new UTF8Encoding(true, true)
    ];

    public static Encoding? DetectBom(ReadOnlySpan<byte> bytes)
    {
        foreach (var encoding in WithPreamble)
            if (bytes.StartsWith(encoding.Preamble))
                return encoding;

        return null;
    }
}

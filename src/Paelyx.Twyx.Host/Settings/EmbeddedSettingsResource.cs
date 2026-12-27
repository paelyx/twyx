using System.Reflection;
using System.Text;

namespace Paelyx.Twyx.Host.Settings;

internal static class EmbeddedSettingsResource
{
    public const string ResourceName = "Paelyx.Twyx.Host.settings.json";

    public static byte[] ReadUtf8Bytes()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' was not found.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    public static string ReadText()
    {
        var bytes = ReadUtf8Bytes();
        var span = bytes.AsSpan();
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
            span = span[3..];
        return Encoding.UTF8.GetString(span);
    }
}

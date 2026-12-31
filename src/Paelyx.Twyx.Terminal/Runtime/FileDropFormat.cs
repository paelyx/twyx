using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Paelyx.Twyx.Application.Operations.Clipboard;

namespace Paelyx.Twyx.Terminal.Runtime;

internal static class FileDropFormat
{
    private const int HeaderSize = 20;
    internal const int MaximumSize = 64 * 1024 * 1024;

    public static byte[]? Encode(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return null;

        var length = HeaderSize + sizeof(char);
        foreach (var path in paths)
        {
            if (!FileClipboardSnapshot.IsValidPath(path))
                return null;
            length += (path.Length + 1) * sizeof(char);
            if (length > MaximumSize)
                return null;
        }

        var bytes = new byte[length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 1); // DROPFILES.fWide
        var position = HeaderSize;
        foreach (var path in paths)
            position += Encoding.Unicode.GetBytes(path, bytes.AsSpan(position)) + sizeof(char);
        return bytes;
    }

    public static IReadOnlyList<string>? Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderSize + 6 || bytes.Length > MaximumSize ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]) == 0)
            return null;

        var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (offset < HeaderSize || offset > bytes.Length - 6 || (offset | bytes.Length) % 2 != 0)
            return null;

        var data = MemoryMarshal.Cast<byte, char>(bytes[offset..]);
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (!data.IsEmpty)
        {
            var end = data.IndexOf('\0');
            if (end == 0)
                return paths.Count > 0 && !data.ContainsAnyExcept('\0') ? paths : null;
            if (end < 0 || end > 32767)
                return null;
            var path = data[..end].ToString();
            if (!FileClipboardSnapshot.IsValidPath(path))
                return null;
            if (seen.Add(path))
                paths.Add(path);
            data = data[(end + 1)..];
        }

        return null;
    }
}

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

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

    public static IEnumerable<string>? Decode(byte[] bytes)
    {
        if (bytes.Length < HeaderSize + 6 || bytes.Length > MaximumSize ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16)) == 0)
            return null;

        var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (offset < HeaderSize || offset > bytes.Length - 6 || (offset | bytes.Length) % 2 != 0)
            return null;

        var data = MemoryMarshal.Cast<byte, char>(bytes.AsSpan(offset));
        if (data[^1] != '\0' || data[^2] != '\0')
            return null;

        return EnumeratePaths(bytes, offset, data.TrimEnd('\0').Length);
    }

    private static IEnumerable<string> EnumeratePaths(byte[] bytes, int offset, int length)
    {
        while (length > 0)
        {
            var data = MemoryMarshal.Cast<byte, char>(bytes.AsSpan(offset));
            var end = data.IndexOf('\0');
            // An empty segment inside the list also invalidates the entire snapshot.
            yield return end > 32767 ? string.Empty : data[..end].ToString();
            offset += (end + 1) * sizeof(char);
            length -= end + 1;
        }
    }
}

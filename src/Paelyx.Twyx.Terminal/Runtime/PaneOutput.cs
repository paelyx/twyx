using System.Buffers;
using System.Text;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class PaneOutput : AnsiOutput
{
    private static readonly string DriveFrameStart = CreateDriveFrameStart();
    private readonly ScreenChanges _changes = new();
    private bool _writingDriveFrame;

    private static string CreateDriveFrameStart()
    {
        var color = TerminalTheme.Default.Cursor.Background;
        return $"\e[4:2;53m\e[58:2::{color.R}:{color.G}:{color.B}m";
    }

    // Overriding AppendOrWriteAttribute disables Terminal.Gui's UTF-8 frame batching.
    // Compact each write independently so retries always start with explicit colors.
    protected override void Write(ReadOnlySpan<byte> output)
    {
        // Terminal.Gui 2.6 has no overline or line color. Translate the reserved
        // bold + underline pair once, before the driver batches the UTF-8 runs.
        if (_writingDriveFrame && (output.IndexOf("\e[1;4m"u8) >= 0 || output.IndexOf("\e[22;24m"u8) >= 0))
        {
            var framed = Encoding.UTF8.GetString(output)
                .Replace("\e[1;4m", DriveFrameStart, StringComparison.Ordinal)
                .Replace("\e[22;24m", "\e[24;55;59m", StringComparison.Ordinal);
            base.Write(Encoding.UTF8.GetBytes(framed));
            return;
        }

        // The driver also calls Write for individual runs before flushing the batch.
        // A single foreground/background pair cannot contain a redundant component.
        var minimumPairLength = "\e[38;2;0;0;0m\e[48;2;0;0;0m"u8.Length;
        if (output.Length < 2 * minimumPairLength || !output.Contains((byte)'\e'))
        {
            base.Write(output);
            return;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(output.Length);
        try
        {
            var length = CompactColors(output, buffer);
            base.Write(length == 0 ? output : buffer.AsSpan(0, length));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Zero means pass through the original bytes. Only cursor positioning preserves
    // known colors across control sequences other than the driver's RGB commands.
    internal static int CompactColors(ReadOnlySpan<byte> input, Span<byte> destination)
    {
        ReadOnlySpan<byte> foreground = default, background = default;
        var start = 0;
        var written = 0;
        var offset = 0;
        while (input[offset..].IndexOf((byte)'\e') is >= 0 and var next)
        {
            var index = offset + next;
            var sequence = input[index..];
            if (!sequence.StartsWith("\e["u8))
                return 0;

            var end = sequence[2..].IndexOfAnyInRange((byte)'@', (byte)'~');
            if (end < 0)
                return 0;
            sequence = sequence[..(end + 3)];
            offset = index + sequence.Length;
            if (sequence[^1] == 'H')
                continue;

            var isForeground = sequence.StartsWith("\e[38;2;"u8);
            if (sequence[^1] != 'm' || (!isForeground && !sequence.StartsWith("\e[48;2;"u8)) ||
                sequence.Count((byte)';') != 4)
            {
                foreground = background = default;
                continue;
            }

            ref var previous = ref (isForeground ? ref foreground : ref background);
            if (!sequence.SequenceEqual(previous))
            {
                previous = sequence;
                continue;
            }

            input[start..index].CopyTo(destination[written..]);
            written += index - start;
            start = offset;
        }

        if (start == 0)
            return 0;
        input[start..].CopyTo(destination[written..]);
        return written + input.Length - start;
    }

    public override void Write(IOutputBuffer buffer)
    {
        try
        {
            _changes.Filter(buffer);
            _writingDriveFrame = PrepareDriveFrame(buffer);
            base.Write(buffer);
        }
        catch
        {
            // Terminal.Gui may retry after a partial write. Redraw everything on retry.
            _changes.Invalidate();
            throw;
        }
        finally
        {
            _writingDriveFrame = false;
        }
    }

    private static bool PrepareDriveFrame(IOutputBuffer buffer)
    {
        if (buffer.Rows == 0 || !buffer.DirtyLines[0] || buffer.Contents is not { } cells)
            return false;

        var frame = TerminalTheme.Default.DriveFrame;
        for (var x = buffer.Cols - 2; x >= 0; x--)
        {
            if (cells[0, x].Attribute != frame)
                continue;

            // End the line style in this write, even if the last edge or cursor
            // did not change when moving between two drives.
            cells[0, x + 1].IsDirty = true;
            return true;
        }

        return false;
    }
}

using System.Buffers;
using System.Text;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class PaneOutput(TerminalTheme theme) : AnsiOutput, IOutput
{
    private static readonly string KittyKeyboardRequest = EscSeqUtils.CSI_EnableKittyKeyboardFlags(EscSeqUtils.KittyKeyboardRequestedFlags);
    private static readonly string NativeKeyboardMode = EscSeqUtils.CSI_EnableKittyKeyboardFlags(KittyKeyboardFlags.None);
    private readonly byte[] _lineColor = CreateLineColor(theme);
    private readonly ScreenChanges _changes = new();
    private int _pendingDriveStyleChanges;

    // ReadConsoleInputW already provides key transitions. With Kitty event reporting,
    // ConPTY can turn an arrow release into another press. Keep the push paired with
    // Terminal.Gui's pop on exit so the shell gets its previous keyboard mode back.
    void IOutput.Write(ReadOnlySpan<char> text) =>
        base.Write(text.SequenceEqual(KittyKeyboardRequest) ? NativeKeyboardMode : text);

    private static byte[] CreateLineColor(TerminalTheme theme)
    {
        var color = theme.Cursor.Background;
        return Encoding.UTF8.GetBytes($"\e[58:2::{color.R}:{color.G}:{color.B}m");
    }

    // Overriding AppendOrWriteAttribute disables Terminal.Gui's UTF-8 frame batching.
    // Compact each write independently so retries always start with explicit colors.
    protected override void Write(ReadOnlySpan<byte> output)
    {
        // Terminal.Gui batches these writes. Each drive run has one start and
        // one reset, possibly in separate writes when clean cells are skipped.
        while (_pendingDriveStyleChanges > 0)
        {
            var start = _pendingDriveStyleChanges % 2 == 0;
            var marker = start ? "\e[1;4m"u8 : "\e[22;24m"u8;
            var index = output.IndexOf(marker);
            if (index < 0)
                break;

            base.Write(output[..index]);
            base.Write(start ? "\e[4;53m"u8 : "\e[24;55;59m"u8);
            if (start && !Force16Colors)
                base.Write(_lineColor);
            output = output[(index + marker.Length)..];
            _pendingDriveStyleChanges--;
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
            _pendingDriveStyleChanges = PrepareDriveFrame(buffer);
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
            _pendingDriveStyleChanges = 0;
        }
    }

    private int PrepareDriveFrame(IOutputBuffer buffer)
    {
        if (buffer.Rows == 0 || !buffer.DirtyLines[0] || buffer.Contents is not { } cells)
            return 0;

        var frame = theme.DriveFrame;
        var runs = 0;
        var lastFrameCell = -1;
        for (var x = 0; x < buffer.Cols; x++)
        {
            ref var cell = ref cells[0, x];
            if (!cell.IsDirty || cell.Attribute is not { } attribute)
                continue;

            var framed = attribute == frame;
            if (framed && lastFrameCell < 0)
                runs++;
            lastFrameCell = framed ? x : -1;
        }

        // If the last dirty cell still uses the line style, include the next
        // cursor or edge so the driver resets it before leaving the row.
        if (lastFrameCell >= 0)
        {
            var x = lastFrameCell + 1;
            while (x < buffer.Cols && (cells[0, x].Attribute is null || cells[0, x].Attribute == frame))
                x++;
            System.Diagnostics.Debug.Assert(x < buffer.Cols, "DrawFrame must end with an unstyled edge.");
            if (x < buffer.Cols)
                cells[0, x].IsDirty = true;
        }

        return runs * 2;
    }
}

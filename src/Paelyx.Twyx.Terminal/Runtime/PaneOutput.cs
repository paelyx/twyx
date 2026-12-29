using System.Buffers;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class PaneOutput : AnsiOutput, IOutput
{
    private static readonly string KittyKeyboardRequest = EscSeqUtils.CSI_EnableKittyKeyboardFlags(EscSeqUtils.KittyKeyboardRequestedFlags);
    private readonly ScreenChanges _changes = new();

    // Keep native Windows key records. Even a zero-flags Kitty push can lose Esc
    // and function keys in WezTerm. Skip its matching pop to preserve the shell's mode.
    void IOutput.Write(ReadOnlySpan<char> text)
    {
        if (!text.SequenceEqual(KittyKeyboardRequest) && !text.SequenceEqual(EscSeqUtils.CSI_DisableKittyKeyboardFlags))
            base.Write(text);
    }

    // Overriding AppendOrWriteAttribute disables Terminal.Gui's UTF-8 frame batching.
    // Compact each write independently so retries always start with explicit colors.
    protected override void Write(ReadOnlySpan<byte> output)
    {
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
            base.Write(buffer);
        }
        catch
        {
            // Terminal.Gui may retry after a partial write. Redraw everything on retry.
            _changes.Invalidate();
            throw;
        }
    }
}

using System.Buffers;
using System.Text;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class PaneOutput(HighlightStyle style = HighlightStyle.Plain) : AnsiOutput, IOutput
{
    public Action<HighlightFrame>? CollectHighlights { get; set; }

    private readonly HighlightFrame _frame = new();

    private static readonly string KittyKeyboardRequest = EscSeqUtils.CSI_EnableKittyKeyboardFlags(EscSeqUtils.KittyKeyboardRequestedFlags);
    private readonly ScreenChanges _changes = new();
    private string? _overlay;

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
        // AnsiOutput 2.6.0 stages cursor moves separately from text runs. Only
        // the final UTF-8 batch starts with a cursor move. Append the masks there
        // so the terminal sees the new row and its corners in one write.
        var overlay = _overlay is not null && StartsWithCursorMove(output) ? _overlay : null;
        // A single foreground/background pair cannot contain a redundant component.
        var minimumPairLength = "\e[38;2;0;0;0m\e[48;2;0;0;0m"u8.Length;
        if (overlay is null && (output.Length < 2 * minimumPairLength || !output.Contains((byte)'\e')))
        {
            base.Write(output);
            return;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(output.Length + (overlay?.Length ?? 0));
        try
        {
            var length = CompactColors(output, buffer);
            if (overlay is not null)
            {
                if (length == 0)
                {
                    output.CopyTo(buffer);
                    length = output.Length;
                }
                length += Encoding.ASCII.GetBytes(overlay, buffer.AsSpan(length));
                _overlay = null;
            }
            base.Write(length == 0 ? output : buffer.AsSpan(0, length));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool StartsWithCursorMove(ReadOnlySpan<byte> output) =>
        output.StartsWith("\e["u8) &&
        output[2..].IndexOfAnyInRange((byte)'@', (byte)'~') is >= 0 and var end &&
        output[end + 2] == 'H';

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
            ReadOnlySpan<CursorHighlight> positions = [];
            if (style != HighlightStyle.Plain && buffer.Contents is { } cells)
            {
                CollectHighlights?.Invoke(_frame);
                positions = _frame.Apply(cells, style);
            }

            _changes.Filter(buffer, positions);
            foreach (var edges in _frame.Applied)
                if (edges.Masked && ScreenChanges.NeedsOverlay(buffer, edges.Position))
                    _overlay += edges.Overlay();
            base.Write(buffer);
            // Headless output has no cursor moves.
            if (_overlay is not null)
                base.Write(_overlay.AsSpan());
        }
        catch
        {
            // Terminal.Gui may retry after a partial write. Redraw everything on retry.
            _changes.Invalidate();
            throw;
        }
        finally
        {
            _overlay = null;
            _frame.Restore();
        }
    }
}

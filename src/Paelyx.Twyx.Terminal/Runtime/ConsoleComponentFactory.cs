using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Time;
using ControlKeyState = Terminal.Gui.Drivers.WindowsConsole.ControlKeyState;
using InputRecord = Terminal.Gui.Drivers.WindowsConsole.InputRecord;

namespace Paelyx.Twyx.Terminal.Runtime;

// Keep the ANSI renderer, but read Windows key records before VT input folds
// Ctrl+Shift+letter and Ctrl+letter into the same control character.
internal sealed class ConsoleComponentFactory(Action wake, TerminalTheme theme) : WindowsComponentFactory
{
    private readonly AnsiComponentFactory _ansi = new(output: new PaneOutput(theme));

    public override IInput<InputRecord> CreateInput() =>
        new ConsoleInput(base.CreateInput(), wake);

    public override IInputProcessor CreateInputProcessor(
        ConcurrentQueue<InputRecord> inputBuffer, ITimeProvider? timeProvider = null)
    {
        var processor = (InputProcessorImpl<InputRecord>)base.CreateInputProcessor(inputBuffer, timeProvider);
        ConverterAccessor<InputRecord>.Get(processor) = new ConsoleKeyConverter(processor.KeyConverter);
        return processor;
    }

    public override IOutput CreateOutput() => _ansi.CreateOutput();

    public override ISizeMonitor CreateSizeMonitor(IOutput output, IOutputBuffer outputBuffer) =>
        _ansi.CreateSizeMonitor(output, outputBuffer);

    // Terminal.Gui 2.6.0 keeps WindowsInputProcessor internal and exposes its converter
    // as read-only. Replace only the converter so the Windows parser still handles paste and mouse input.
    private static class ConverterAccessor<T> where T : struct
    {
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<KeyConverter>k__BackingField")]
        internal static extern ref IKeyConverter<T> Get(InputProcessorImpl<T> processor);
    }

    private sealed class ConsoleKeyConverter(IKeyConverter<InputRecord> windows) : IKeyConverter<InputRecord>
    {
        private const ControlKeyState CtrlOrAlt = ControlKeyState.LeftControlPressed | ControlKeyState.RightControlPressed |
            ControlKeyState.LeftAltPressed | ControlKeyState.RightAltPressed;
        private const ControlKeyState AltGr = ControlKeyState.LeftControlPressed | ControlKeyState.RightAltPressed;

        public Key ToKey(InputRecord record)
        {
            // ConsoleInput hides the character from the ANSI parser for a native Esc.
            if (record.KeyEvent is { wVirtualKeyCode: VK.ESCAPE, UnicodeChar: '\0' })
                record.KeyEvent.UnicodeChar = '\e';

            var input = record.KeyEvent;
            if (char.IsControl(input.UnicodeChar) || char.IsSurrogate(input.UnicodeChar))
                return windows.ToKey(record);

            // Windows reports AltGr as left Ctrl + right Alt. Its character is text, not a shortcut.
            var modifiers = input.dwControlKeyState & CtrlOrAlt;
            if (modifiers == AltGr)
                return new AltGrKey(input.UnicodeChar);

            var physical = (KeyCode)input.wVirtualKeyCode;
            if (modifiers != 0 || physical is not (>= KeyCode.A and <= KeyCode.Z or >= KeyCode.D0 and <= KeyCode.D9))
                return windows.ToKey(record);

            // Shift is part of the shortcut even when the layout produces a symbol such as '@'.
            var shift = (input.dwControlKeyState & ControlKeyState.ShiftPressed) != 0 ? KeyCode.ShiftMask : KeyCode.Null;
            return new Key(physical | shift)
            {
                BaseLayoutKeyCode = physical,
                AssociatedText = input.UnicodeChar.ToString()
            };
        }

        public InputRecord ToKeyInfo(Key key) => windows.ToKeyInfo(key);
    }
}

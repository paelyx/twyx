using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Time;
using ControlKeyState = Terminal.Gui.Drivers.WindowsConsole.ControlKeyState;
using InputRecord = Terminal.Gui.Drivers.WindowsConsole.InputRecord;

namespace Paelyx.Twyx.Terminal.Runtime;

// Keep the ANSI renderer, but read Windows key records before VT input folds
// Ctrl+Shift+letter and Ctrl+letter into the same control character.
internal sealed class ConsoleComponentFactory(Action wake, PaneOutput output) : WindowsComponentFactory
{
    private readonly AnsiComponentFactory _ansi = new(output: output);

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
            var isPrintable = !char.IsControl(input.UnicodeChar) && !char.IsSurrogate(input.UnicodeChar);
            var modifiers = input.dwControlKeyState & CtrlOrAlt;
            var hasBracketBase = TryGetBracketBaseKey(input.wVirtualKeyCode, out var bracketKey);
            if (!isPrintable)
            {
                if (hasBracketBase && modifiers != AltGr &&
                    (modifiers & (ControlKeyState.LeftAltPressed | ControlKeyState.RightAltPressed)) != 0)
                {
                    return CreateBracketKey(bracketKey, input.dwControlKeyState, associatedText: "");
                }

                return windows.ToKey(record);
            }

            // Windows reports AltGr as left Ctrl + right Alt. Its character is text, not a shortcut.
            if (modifiers == AltGr)
                return new AltGrKey(input.UnicodeChar);

            if (hasBracketBase &&
                (modifiers == 0 || (modifiers & (ControlKeyState.LeftAltPressed | ControlKeyState.RightAltPressed)) != 0))
            {
                return CreateBracketKey(bracketKey, input.dwControlKeyState, input.UnicodeChar.ToString());
            }

            var physical = (KeyCode)input.wVirtualKeyCode;
            if (modifiers != 0)
                return windows.ToKey(record);

            if (physical is >= KeyCode.A and <= KeyCode.Z or >= KeyCode.D0 and <= KeyCode.D9)
            {
                // Shift is part of the shortcut even when the layout produces a symbol such as '@'.
                var shift = (input.dwControlKeyState & ControlKeyState.ShiftPressed) != 0 ? KeyCode.ShiftMask : KeyCode.Null;
                return new Key(physical | shift)
                {
                    BaseLayoutKeyCode = physical,
                    AssociatedText = input.UnicodeChar.ToString()
                };
            }

            var converted = windows.ToKey(record);
            if (IsOemKey(input.wVirtualKeyCode))
            {
                return new Key(converted.KeyCode)
                {
                    BaseLayoutKeyCode = converted.BaseLayoutKeyCode,
                    AssociatedText = input.UnicodeChar.ToString()
                };
            }

            return converted;
        }

        private static bool TryGetBracketBaseKey(VK virtualKey, out KeyCode key)
        {
            key = virtualKey switch
            {
                VK.OEM_4 => (KeyCode)'[',
                VK.OEM_6 => (KeyCode)']',
                _ => KeyCode.Null
            };
            return key != KeyCode.Null;
        }

        private static Key CreateBracketKey(KeyCode bracketKey, ControlKeyState state, string associatedText)
        {
            var ctrl = (state & (ControlKeyState.LeftControlPressed | ControlKeyState.RightControlPressed)) != 0 ? KeyCode.CtrlMask : KeyCode.Null;
            var alt = (state & (ControlKeyState.LeftAltPressed | ControlKeyState.RightAltPressed)) != 0 ? KeyCode.AltMask : KeyCode.Null;
            var shift = (state & ControlKeyState.ShiftPressed) != 0 ? KeyCode.ShiftMask : KeyCode.Null;
            return new Key(bracketKey | ctrl | alt | shift)
            {
                BaseLayoutKeyCode = bracketKey,
                AssociatedText = associatedText
            };
        }

        private static bool IsOemKey(VK virtualKey) =>
            (uint)virtualKey is (>= 0xBA and <= 0xC0) or (>= 0xDB and <= 0xDF) or 0xE2;

        public InputRecord ToKeyInfo(Key key) => windows.ToKeyInfo(key);
    }
}

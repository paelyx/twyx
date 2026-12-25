using System.Diagnostics.CodeAnalysis;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal;

public readonly record struct KeyGesture(KeyCode Key, bool Ctrl = false, bool Alt = false, bool Shift = false)
{
    public bool Matches(Key key)
    {
        if (key.IsCtrl != Ctrl || key.IsAlt != Alt || key.IsShift != Shift)
            return false;

        var physical = NormalizePhysicalKey(key);
        return physical == Key;
    }

    public string Format()
    {
        var keyName = FormatKey(Key);
        if (!Ctrl && !Alt && !Shift)
            return keyName;

        var parts = new List<string>(4);
        if (Ctrl)
            parts.Add("Ctrl");
        if (Alt)
            parts.Add("Alt");
        if (Shift)
            parts.Add("Shift");
        parts.Add(keyName);
        return string.Join('+', parts);
    }

    public override string ToString() => Format();

    public static bool TryParse(string? text, out KeyGesture gesture, [NotNullWhen(false)] out string? error)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Keybinding must not be empty.";
            return false;
        }

        var parts = text.Split('+');
        var ctrl = false;
        var alt = false;
        var shift = false;
        KeyCode? key = null;

        foreach (var rawPart in parts)
        {
            var token = rawPart.Trim();
            if (token.Length == 0)
            {
                error = $"Invalid keybinding '{text}'.";
                return false;
            }

            if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Control", StringComparison.OrdinalIgnoreCase))
            {
                if (ctrl)
                {
                    error = $"Duplicate modifier 'Ctrl' in '{text}'.";
                    return false;
                }

                ctrl = true;
                continue;
            }

            if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
            {
                if (alt)
                {
                    error = $"Duplicate modifier 'Alt' in '{text}'.";
                    return false;
                }

                alt = true;
                continue;
            }

            if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                if (shift)
                {
                    error = $"Duplicate modifier 'Shift' in '{text}'.";
                    return false;
                }

                shift = true;
                continue;
            }

            if (key is not null)
            {
                error = $"Multiple keys specified in '{text}'.";
                return false;
            }

            if (!TryParseKeyToken(token, out var parsedKey))
            {
                error = $"Unknown key '{token}' in '{text}'.";
                return false;
            }

            key = parsedKey;
        }

        if (key is null)
        {
            error = $"Missing key in '{text}'.";
            return false;
        }

        gesture = new KeyGesture(key.Value, ctrl, alt, shift);
        error = null;
        return true;
    }

    internal static KeyCode NormalizePhysicalKey(Key key)
    {
        var baseLayout = key.BaseLayoutKeyCode;
        if (baseLayout != KeyCode.Null)
        {
            var normalizedBase = NormalizeLetterCase(baseLayout);
            if (normalizedBase != KeyCode.Null)
                return normalizedBase;
        }

        var raw = key.KeyCode & ~(KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask);
        return NormalizeLetterCase(raw);
    }

    private static KeyCode NormalizeLetterCase(KeyCode code)
    {
        var value = (uint)code;
        if (value is >= 'a' and <= 'z')
            return (KeyCode)(value - ('a' - 'A'));
        return code;
    }

    private static bool TryParseKeyToken(string token, out KeyCode key)
    {
        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is >= 'A' and <= 'Z')
            {
                key = (KeyCode)ch;
                return true;
            }

            if (ch is >= '0' and <= '9')
            {
                key = (KeyCode)ch;
                return true;
            }
        }

        key = token.ToUpperInvariant() switch
        {
            "F1" => KeyCode.F1,
            "F2" => KeyCode.F2,
            "F3" => KeyCode.F3,
            "F4" => KeyCode.F4,
            "F5" => KeyCode.F5,
            "F6" => KeyCode.F6,
            "F7" => KeyCode.F7,
            "F8" => KeyCode.F8,
            "F9" => KeyCode.F9,
            "F10" => KeyCode.F10,
            "F11" => KeyCode.F11,
            "F12" => KeyCode.F12,
            "DEL" or "DELETE" => KeyCode.Delete,
            "ESC" or "ESCAPE" => KeyCode.Esc,
            "INS" or "INSERT" => KeyCode.Insert,
            "BACKSPACE" => KeyCode.Backspace,
            "ENTER" or "RETURN" => KeyCode.Enter,
            "TAB" => KeyCode.Tab,
            "SPACE" => KeyCode.Space,
            "HOME" => KeyCode.Home,
            "END" => KeyCode.End,
            "PAGEUP" or "PGUP" => KeyCode.PageUp,
            "PAGEDOWN" or "PGDN" => KeyCode.PageDown,
            "UP" => KeyCode.CursorUp,
            "DOWN" => KeyCode.CursorDown,
            "LEFT" => KeyCode.CursorLeft,
            "RIGHT" => KeyCode.CursorRight,
            _ => KeyCode.Null
        };

        return key != KeyCode.Null;
    }

    private static string FormatKey(KeyCode key) => key switch
    {
        KeyCode.F1 => "F1",
        KeyCode.F2 => "F2",
        KeyCode.F3 => "F3",
        KeyCode.F4 => "F4",
        KeyCode.F5 => "F5",
        KeyCode.F6 => "F6",
        KeyCode.F7 => "F7",
        KeyCode.F8 => "F8",
        KeyCode.F9 => "F9",
        KeyCode.F10 => "F10",
        KeyCode.F11 => "F11",
        KeyCode.F12 => "F12",
        KeyCode.Delete => "Del",
        KeyCode.Esc => "Esc",
        KeyCode.Insert => "Ins",
        KeyCode.Backspace => "Backspace",
        KeyCode.Enter => "Enter",
        KeyCode.Tab => "Tab",
        KeyCode.Space => "Space",
        KeyCode.Home => "Home",
        KeyCode.End => "End",
        KeyCode.PageUp => "PageUp",
        KeyCode.PageDown => "PageDown",
        KeyCode.CursorUp => "Up",
        KeyCode.CursorDown => "Down",
        KeyCode.CursorLeft => "Left",
        KeyCode.CursorRight => "Right",
        _ when (uint)key is >= 'A' and <= 'Z' => ((char)(uint)key).ToString(),
        _ when (uint)key is >= '0' and <= '9' => ((char)(uint)key).ToString(),
        _ => key.ToString()
    };
}

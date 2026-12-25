using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal;

public sealed class CommandKeyBindings
{
    private static readonly FrozenDictionary<string, FileCommand> CommandNames =
        new Dictionary<string, FileCommand>(StringComparer.Ordinal)
        {
            ["rename"] = FileCommand.Rename,
            ["copy"] = FileCommand.Copy,
            ["move"] = FileCommand.Move,
            ["recycle"] = FileCommand.Recycle,
            ["deletePermanently"] = FileCommand.DeletePermanently,
            ["newFile"] = FileCommand.NewFile,
            ["cancelOperation"] = FileCommand.CancelOperation
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<FileCommand, KeyGesture> DefaultGestures =
        new Dictionary<FileCommand, KeyGesture>
        {
            [FileCommand.Rename] = new(KeyCode.F2),
            [FileCommand.Copy] = new(KeyCode.F5),
            [FileCommand.Move] = new(KeyCode.F6),
            [FileCommand.Recycle] = new(KeyCode.Delete),
            [FileCommand.DeletePermanently] = new(KeyCode.Delete, Shift: true),
            [FileCommand.NewFile] = new(KeyCode.N, Ctrl: true),
            [FileCommand.CancelOperation] = new(KeyCode.Esc)
        }.ToFrozenDictionary();

    private readonly FrozenDictionary<FileCommand, KeyGesture> _byCommand;
    private readonly FrozenDictionary<KeyGesture, FileCommand> _byGesture;

    public static CommandKeyBindings Default { get; } = new(DefaultGestures);

    private CommandKeyBindings(IReadOnlyDictionary<FileCommand, KeyGesture> byCommand)
    {
        _byCommand = byCommand.ToFrozenDictionary();
        _byGesture = byCommand.ToFrozenDictionary(pair => pair.Value, pair => pair.Key);
    }

    public static bool TryBuild(
        IReadOnlyDictionary<string, string?>? overrides,
        [NotNullWhen(true)] out CommandKeyBindings? result,
        [NotNullWhen(false)] out string? error)
    {
        result = null;
        var merged = new Dictionary<FileCommand, KeyGesture>(DefaultGestures);

        if (overrides is not null)
        {
            foreach (var (name, rawValue) in overrides)
            {
                if (!CommandNames.TryGetValue(name, out var command))
                {
                    error = $"Unknown keybinding command '{name}'.";
                    return false;
                }

                if (rawValue is null)
                {
                    merged.Remove(command);
                    continue;
                }

                if (!KeyGesture.TryParse(rawValue, out var gesture, out var parseError))
                {
                    error = $"Invalid keybinding for '{name}': {parseError}";
                    return false;
                }

                merged[command] = gesture;
            }
        }

        var seen = new Dictionary<KeyGesture, FileCommand>();
        foreach (var (command, gesture) in merged)
        {
            if (KeyboardInput.IsReserved(gesture))
            {
                error = $"Keybinding '{gesture.Format()}' for '{command}' conflicts with a reserved navigation or quit key.";
                return false;
            }

            if (seen.TryGetValue(gesture, out var existing))
            {
                error = $"Keybinding '{gesture.Format()}' is assigned to both '{existing}' and '{command}'.";
                return false;
            }

            seen[gesture] = command;
        }

        result = new CommandKeyBindings(merged);
        error = null;
        return true;
    }

    public KeyGesture? GetGesture(FileCommand command) =>
        _byCommand.TryGetValue(command, out var gesture) ? gesture : null;

    public bool TryGetCommand(Key key, out FileCommand command)
    {
        var physical = KeyGesture.NormalizePhysicalKey(key);
        if (physical == KeyCode.Null)
        {
            command = default;
            return false;
        }

        var gesture = new KeyGesture(physical, key.IsCtrl, key.IsAlt, key.IsShift);
        return _byGesture.TryGetValue(gesture, out command);
    }
}

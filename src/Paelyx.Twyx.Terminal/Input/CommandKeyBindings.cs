using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal.Input;

public sealed class CommandKeyBindings
{
    private static readonly FrozenDictionary<string, FileCommand> CommandNames =
        new Dictionary<string, FileCommand>(StringComparer.Ordinal)
        {
            ["rename"] = FileCommand.Rename,
            ["copy"] = FileCommand.Copy,
            ["move"] = FileCommand.Move,
            ["newFolder"] = FileCommand.NewFolder,
            ["recycle"] = FileCommand.Recycle,
            ["deletePermanently"] = FileCommand.DeletePermanently,
            ["newFile"] = FileCommand.NewFile,
            ["cancelOperation"] = FileCommand.CancelOperation
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<FileCommand, KeyGesture> FallbackGestures =
        new Dictionary<FileCommand, KeyGesture>
        {
            [FileCommand.Rename] = new(KeyCode.F2),
            [FileCommand.Copy] = new(KeyCode.F5),
            [FileCommand.Move] = new(KeyCode.F6),
            [FileCommand.NewFolder] = new(KeyCode.F7),
            [FileCommand.Recycle] = new(KeyCode.Delete),
            [FileCommand.DeletePermanently] = new(KeyCode.Delete, Shift: true),
            [FileCommand.NewFile] = new(KeyCode.N, Ctrl: true),
            [FileCommand.CancelOperation] = new(KeyCode.Esc)
        }.ToFrozenDictionary();

    // Commands added after the initial schemaVersion 1 release. If an older user config omits one of these
    // and already assigned its default key to another command, keep the user's binding, leave the new command
    // unbound, and emit a warning instead of discarding the entire user config.
    private static readonly FrozenSet<FileCommand> BackwardCompatibleDefaults =
        new HashSet<FileCommand> { FileCommand.NewFolder }.ToFrozenSet();

    private readonly FrozenDictionary<FileCommand, KeyGesture> _byCommand;
    private readonly FrozenDictionary<KeyGesture, FileCommand> _byGesture;

    public static CommandKeyBindings Default { get; } = new(FallbackGestures);

    private CommandKeyBindings(IReadOnlyDictionary<FileCommand, KeyGesture> byCommand)
    {
        _byCommand = byCommand.ToFrozenDictionary();
        _byGesture = byCommand.ToFrozenDictionary(pair => pair.Value, pair => pair.Key);
    }

    public static bool TryBuild(
        IReadOnlyDictionary<string, string?>? overrides,
        [NotNullWhen(true)] out CommandKeyBindings? result,
        [NotNullWhen(false)] out string? error,
        CommandKeyBindings? baseDefaults = null) =>
        TryBuild(overrides, out result, out error, out _, baseDefaults);

    public static bool TryBuild(
        IReadOnlyDictionary<string, string?>? overrides,
        [NotNullWhen(true)] out CommandKeyBindings? result,
        [NotNullWhen(false)] out string? error,
        out string? nonFatalWarning,
        CommandKeyBindings? baseDefaults = null)
    {
        result = null;
        nonFatalWarning = null;
        var merged = new Dictionary<FileCommand, KeyGesture>(baseDefaults?._byCommand ?? FallbackGestures);
        var explicitlySet = new HashSet<FileCommand>();
        List<string>? deferredWarnings = null;

        if (overrides is not null && !TryApplyOverrides(overrides, merged, explicitlySet, ref deferredWarnings, out error))
            return false;

        ResolveBackwardCompatibleConflicts(merged, explicitlySet, ref deferredWarnings);

        if (!TryValidateMergedBindings(merged, out error))
            return false;

        result = new CommandKeyBindings(merged);
        error = null;
        nonFatalWarning = deferredWarnings is not null ? string.Join(" ", deferredWarnings) : null;
        return true;
    }

    public static bool TryBuildStrict(
        IReadOnlyDictionary<string, string?> rawBindings,
        [NotNullWhen(true)] out CommandKeyBindings? result,
        [NotNullWhen(false)] out string? error)
    {
        result = null;
        var emptyBase = new CommandKeyBindings(new Dictionary<FileCommand, KeyGesture>());
        if (!TryBuild(rawBindings, out result, out error, out var warning, emptyBase))
            return false;
        if (warning is null)
            return true;

        result = null;
        error = warning;
        return false;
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

    private static bool TryApplyOverrides(
        IReadOnlyDictionary<string, string?> overrides,
        Dictionary<FileCommand, KeyGesture> merged,
        HashSet<FileCommand> explicitlySet,
        ref List<string>? deferredWarnings,
        [NotNullWhen(false)] out string? error)
    {
        foreach (var (name, rawValue) in overrides)
        {
            if (!CommandNames.TryGetValue(name, out var command))
            {
                error = $"Unknown keybinding command '{name}'.";
                return false;
            }

            explicitlySet.Add(command);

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

            if (gesture == new KeyGesture(KeyCode.R, Ctrl: true))
            {
                merged.Remove(command);
                deferredWarnings ??= [];
                deferredWarnings.Add($"Ctrl+R is reserved for Refresh. The '{name}' command was left unbound.");
                continue;
            }

            if (KeyboardInput.IsSortGesture(gesture))
            {
                merged[command] = gesture;
                deferredWarnings ??= [];
                deferredWarnings.Add(
                    $"Keybinding '{gesture.Format()}' for '{name}' conflicts with a built-in sort shortcut; keeping the '{name}' binding.");
                continue;
            }

            merged[command] = gesture;
        }

        error = null;
        return true;
    }

    private static void ResolveBackwardCompatibleConflicts(
        Dictionary<FileCommand, KeyGesture> merged,
        HashSet<FileCommand> explicitlySet,
        ref List<string>? deferredWarnings)
    {
        foreach (var compatCommand in BackwardCompatibleDefaults)
        {
            if (explicitlySet.Contains(compatCommand) || !merged.TryGetValue(compatCommand, out var defaultGesture))
                continue;

            FileCommand? conflictingUserCommand = null;
            foreach (var (otherCommand, otherGesture) in merged)
            {
                if (otherCommand != compatCommand && explicitlySet.Contains(otherCommand) && otherGesture == defaultGesture)
                {
                    conflictingUserCommand = otherCommand;
                    break;
                }
            }

            if (conflictingUserCommand is { } owner)
            {
                merged.Remove(compatCommand);
                deferredWarnings ??= [];
                deferredWarnings.Add(
                    $"Default key '{defaultGesture.Format()}' for '{compatCommand}' is already assigned to '{owner}'; '{compatCommand}' was left unbound.");
            }
        }
    }

    private static bool TryValidateMergedBindings(
        Dictionary<FileCommand, KeyGesture> merged,
        [NotNullWhen(false)] out string? error)
    {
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

        error = null;
        return true;
    }
}

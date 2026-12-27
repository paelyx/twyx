using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal.Input;

public sealed class CommandKeyBindings
{
    private readonly FrozenDictionary<(InputContext Context, KeyGesture Gesture), KeyAction> _byContextAndGesture;
    private readonly FrozenDictionary<(InputContext Context, KeyAction Action), KeyGesture[]> _byContextAndAction;

    public static CommandKeyBindings Empty { get; } = new(
        new Dictionary<(InputContext, KeyGesture), KeyAction>(),
        new Dictionary<(InputContext, KeyAction), KeyGesture[]>());

    private CommandKeyBindings(
        Dictionary<(InputContext Context, KeyGesture Gesture), KeyAction> byContextAndGesture,
        Dictionary<(InputContext Context, KeyAction Action), KeyGesture[]> byContextAndAction)
    {
        _byContextAndGesture = byContextAndGesture.ToFrozenDictionary();
        _byContextAndAction = byContextAndAction.ToFrozenDictionary();
    }

    public static bool TryBuildStrict(
        IReadOnlyDictionary<string, KeybindingOverride> rawBindings,
        [NotNullWhen(true)] out CommandKeyBindings? result,
        [NotNullWhen(false)] out string? error)
    {
        result = null;

        foreach (var (id, entry) in rawBindings)
        {
            if (!KeyActionCatalog.TryGetById(id, out _))
            {
                error = $"Unknown keybinding action '{id}' in embedded defaults.";
                return false;
            }

            if (entry.IsInvalid)
            {
                error = entry.Error ?? $"Invalid keybinding for '{id}' in embedded defaults.";
                return false;
            }

            if (entry.Gestures is null || entry.Gestures.Count == 0)
            {
                error = $"Keybinding '{id}' in embedded defaults must define at least one shortcut.";
                return false;
            }
        }

        foreach (var descriptor in KeyActionCatalog.All)
        {
            if (!rawBindings.ContainsKey(descriptor.Id))
            {
                error = $"Missing required keybinding '{descriptor.Id}' in embedded defaults.";
                return false;
            }
        }

        var built = Build(rawBindings, Empty, out var warnings, strictMode: true);
        if (warnings.Count > 0)
        {
            error = warnings[0];
            return false;
        }

        result = built;
        error = null;
        return true;
    }

    public static CommandKeyBindings Build(
        IReadOnlyDictionary<string, KeybindingOverride>? overrides,
        CommandKeyBindings baseDefaults,
        out IReadOnlyList<string> warnings) =>
        Build(overrides, baseDefaults, out warnings, strictMode: false);

    private static CommandKeyBindings Build(
        IReadOnlyDictionary<string, KeybindingOverride>? overrides,
        CommandKeyBindings baseDefaults,
        out IReadOnlyList<string> warnings,
        bool strictMode)
    {
        var warningList = new List<string>();
        var explicitMap = new Dictionary<KeyAction, IReadOnlyList<KeyGesture>>();

        if (overrides is not null)
        {
            foreach (var (id, entry) in overrides.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
            {
                if (!KeyActionCatalog.TryGetById(id, out var descriptor))
                {
                    warningList.Add($"Unknown keybinding action '{id}' was ignored.");
                    continue;
                }

                if (entry.IsInvalid)
                {
                    explicitMap[descriptor.Action] = Array.Empty<KeyGesture>();
                    warningList.Add(entry.Error ?? $"Invalid keybinding for '{id}'; '{id}' was left unbound.");
                    continue;
                }

                explicitMap[descriptor.Action] = entry.Gestures ?? Array.Empty<KeyGesture>();
            }
        }

        var byContextAndGesture = new Dictionary<(InputContext, KeyGesture), KeyAction>();
        var byContextAndAction = new Dictionary<(InputContext, KeyAction), KeyGesture[]>();

        foreach (var context in KeyActionCatalog.LeafContexts)
        {
            var isTextFieldContext = context is InputContext.DialogTextField or InputContext.GoToPath;
            var contextName = KeyActionCatalog.GetContextDisplayName(context);

            // Phase 1: Collect all explicit gestures for this context.
            var explicitClaims = new Dictionary<KeyGesture, List<KeyAction>>();
            var explicitCandidateOrder = new Dictionary<KeyAction, List<KeyGesture>>();

            foreach (var descriptor in KeyActionCatalog.All)
            {
                if (!descriptor.Contexts.HasFlag(context))
                    continue;

                if (!explicitMap.TryGetValue(descriptor.Action, out var gestures))
                    continue;

                var allowedForAction = new List<KeyGesture>(gestures.Count);
                foreach (var gesture in gestures)
                {
                    if (isTextFieldContext && KeyActionCatalog.IsReservedForTextEditing(gesture))
                    {
                        warningList.Add(
                            $"In {contextName}, '{gesture.Format()}' is reserved for text editing; '{descriptor.Id}' cannot use it in this context.");
                        continue;
                    }

                    allowedForAction.Add(gesture);
                    if (!explicitClaims.TryGetValue(gesture, out var owners))
                    {
                        owners = [];
                        explicitClaims[gesture] = owners;
                    }

                    owners.Add(descriptor.Action);
                }

                explicitCandidateOrder[descriptor.Action] = allowedForAction;
            }

            var excludedExplicit = new Dictionary<KeyGesture, string[]>();
            foreach (var (gesture, owners) in explicitClaims.OrderBy(static p => p.Key.Format(), StringComparer.Ordinal))
            {
                if (owners.Count <= 1)
                    continue;

                var ownerIds = owners
                    .Select(static a => KeyActionCatalog.GetDescriptor(a).Id)
                    .OrderBy(static id => id, StringComparer.Ordinal)
                    .ToArray();
                excludedExplicit[gesture] = ownerIds;
                warningList.Add(
                    $"In {contextName}, '{gesture.Format()}' is assigned to multiple actions ({string.Join(", ", ownerIds)}); '{gesture.Format()}' was disabled for all of them in {contextName}.");
            }

            foreach (var (action, candidates) in explicitCandidateOrder)
            {
                var accepted = new List<KeyGesture>(candidates.Count);
                foreach (var gesture in candidates)
                {
                    if (excludedExplicit.ContainsKey(gesture))
                        continue;

                    byContextAndGesture[(context, gesture)] = action;
                    accepted.Add(gesture);
                }

                if (accepted.Count > 0)
                    byContextAndAction[(context, action)] = accepted.ToArray();
            }

            if (strictMode)
                continue;

            // Phase 2: Inherit omitted actions from shipped defaults, skipping only conflicting gestures.
            foreach (var descriptor in KeyActionCatalog.All)
            {
                if (!descriptor.Contexts.HasFlag(context))
                    continue;

                if (explicitMap.ContainsKey(descriptor.Action))
                    continue;

                var defaultGestures = baseDefaults.GetGestures(context, descriptor.Action);
                if (defaultGestures.Count == 0)
                    continue;

                var accepted = new List<KeyGesture>(defaultGestures.Count);
                List<(KeyGesture Gesture, string ActiveOwnerDescription)>? skipped = null;

                foreach (var gesture in defaultGestures)
                {
                    if (isTextFieldContext && KeyActionCatalog.IsReservedForTextEditing(gesture))
                    {
                        warningList.Add(
                            $"In {contextName}, default '{gesture.Format()}' for '{descriptor.Id}' conflicts with text editing and was skipped.");
                        continue;
                    }

                    if (byContextAndGesture.TryGetValue((context, gesture), out var explicitOwner))
                    {
                        skipped ??= [];
                        skipped.Add((gesture, $"'{KeyActionCatalog.GetDescriptor(explicitOwner).Id}' keeps '{gesture.Format()}'"));
                        continue;
                    }

                    if (excludedExplicit.TryGetValue(gesture, out var conflictingOwners))
                    {
                        skipped ??= [];
                        skipped.Add((gesture, $"explicit conflict between {string.Join(", ", conflictingOwners)} disabled '{gesture.Format()}'"));
                        continue;
                    }

                    byContextAndGesture[(context, gesture)] = descriptor.Action;
                    accepted.Add(gesture);
                }

                if (accepted.Count > 0)
                    byContextAndAction[(context, descriptor.Action)] = accepted.ToArray();

                if (skipped is not null)
                {
                    var remainingText = accepted.Count > 0
                        ? $"'{descriptor.Id}' remains bound to {string.Join(", ", accepted.Select(static g => $"'{g.Format()}'"))}"
                        : $"'{descriptor.Id}' was left unbound";
                    foreach (var (gesture, ownerDescription) in skipped)
                    {
                        warningList.Add(
                            $"In {contextName}, default '{gesture.Format()}' for '{descriptor.Id}' conflicts because {ownerDescription}; {remainingText} in {contextName}.");
                    }
                }
            }
        }

        if (!strictMode && warningList.Count > 0)
            warningList.Add("Edit keybindings in settings.json or run 'twyx --reset-keybindings' to restore defaults.");

        warnings = warningList;
        return new CommandKeyBindings(byContextAndGesture, byContextAndAction);
    }

    public bool TryGetAction(InputContext context, Key key, out KeyAction action)
    {
        var physical = KeyGesture.NormalizePhysicalKey(key);
        if (physical == KeyCode.Null)
        {
            action = default;
            return false;
        }

        var gesture = new KeyGesture(physical, key.IsCtrl, key.IsAlt, key.IsShift);
        return _byContextAndGesture.TryGetValue((context, gesture), out action);
    }

    public bool TryGetAction(InputContext context, KeyGesture gesture, out KeyAction action) =>
        _byContextAndGesture.TryGetValue((context, gesture), out action);

    public IReadOnlyList<KeyGesture> GetGestures(InputContext context, KeyAction action) =>
        _byContextAndAction.TryGetValue((context, action), out var gestures)
            ? gestures
            : Array.Empty<KeyGesture>();

    public KeyGesture? GetPrimaryGesture(InputContext context, KeyAction action) =>
        _byContextAndAction.TryGetValue((context, action), out var gestures) && gestures.Length > 0
            ? gestures[0]
            : null;

    public KeyGesture? GetGesture(FileCommand command) =>
        GetPrimaryGesture(InputContext.Pane, KeyActionCatalog.GetAction(command));

    public KeyGesture? GetGesture(NavigationCommand command) =>
        GetPrimaryGesture(InputContext.Pane, KeyActionCatalog.GetAction(command));

    public bool TryGetCommand(Key key, out FileCommand command)
    {
        if (TryGetAction(InputContext.Pane, key, out var action) &&
            KeyActionCatalog.GetDescriptor(action).FileCommand is { } fileCommand)
        {
            command = fileCommand;
            return true;
        }

        command = default;
        return false;
    }

    public bool TryGetNavigationCommand(Key key, out NavigationCommand command)
    {
        if (TryGetAction(InputContext.Pane, key, out var action) &&
            KeyActionCatalog.GetDescriptor(action).NavigationCommand is { } navCommand)
        {
            command = navCommand;
            return true;
        }

        command = default;
        return false;
    }
}

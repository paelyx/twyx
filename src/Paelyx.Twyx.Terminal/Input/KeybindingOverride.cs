namespace Paelyx.Twyx.Terminal.Input;

public sealed record KeybindingOverride(
    IReadOnlyList<KeyGesture>? Gestures,
    bool IsInvalid = false,
    string? Error = null)
{
    public static KeybindingOverride Disabled { get; } = new(Array.Empty<KeyGesture>());

    public static KeybindingOverride Valid(IReadOnlyList<KeyGesture> gestures) => new(gestures);

    public static KeybindingOverride Invalid(string error) => new(null, IsInvalid: true, Error: error);
}

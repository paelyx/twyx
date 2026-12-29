using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal.Input;

// The resulting character can itself be bound (e.g. Space), but has no shortcut to dispatch.
internal sealed class AltGrKey(char character) : Key(character);

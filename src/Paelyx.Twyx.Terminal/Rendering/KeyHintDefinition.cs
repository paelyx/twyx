using Paelyx.Twyx.Terminal.Input;

namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct KeyHintDefinition(
    KeyAction Action,
    string Label,
    string CompactLabel,
    string ShortLabel,
    FileCommand? RequiredFileCommand = null);

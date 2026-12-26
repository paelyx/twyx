using Paelyx.Twyx.Terminal.Input;

namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct KeyHintDefinition(
    FileCommand Command,
    string Label,
    string CompactLabel,
    string ShortLabel);

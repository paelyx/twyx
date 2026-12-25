namespace Paelyx.Twyx.Terminal;

internal readonly record struct KeyHintDefinition(
    FileCommand Command,
    string Label,
    string CompactLabel,
    string ShortLabel);

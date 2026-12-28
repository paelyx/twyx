using Paelyx.Twyx.Terminal.Input;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal readonly record struct KeybindingsHelpLine(
    string Text,
    string EntryKey,
    int LineOffsetInEntry,
    KeyAction? Action = null);

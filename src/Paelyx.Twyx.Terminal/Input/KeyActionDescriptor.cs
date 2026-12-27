using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Input;

public sealed record KeyActionDescriptor(
    KeyAction Action,
    string Id,
    string Description,
    InputContext Contexts,
    KeyHelpGroup HelpGroup,
    NavigationCommand? NavigationCommand = null,
    FileCommand? FileCommand = null,
    PaneSide? DriveSide = null,
    char? DriveLetter = null,
    string? HintLabel = null,
    string? HintCompactLabel = null,
    string? HintShortLabel = null);

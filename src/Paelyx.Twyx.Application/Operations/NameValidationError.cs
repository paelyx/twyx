namespace Paelyx.Twyx.Application.Operations;

public enum NameValidationError
{
    Empty,
    DotName,
    ContainsSeparator,
    InvalidCharacters,
    TrailingDotOrSpace,
    ReservedDeviceName
}

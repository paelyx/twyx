namespace Paelyx.Twyx.Application.Operations.Validation;

public enum NameValidationError
{
    Empty,
    DotName,
    ContainsSeparator,
    InvalidCharacters,
    TrailingDotOrSpace,
    ReservedDeviceName
}

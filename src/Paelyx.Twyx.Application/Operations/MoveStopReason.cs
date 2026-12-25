namespace Paelyx.Twyx.Application.Operations;

public enum MoveStopReason
{
    SourceChanged,
    DestinationMissing,
    DestinationChanged,
    VerificationFailed,
    VerifiedFileRemovalFailed,
    RemovalFailed
}

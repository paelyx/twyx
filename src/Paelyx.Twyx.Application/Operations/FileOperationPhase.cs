namespace Paelyx.Twyx.Application.Operations;

public enum FileOperationPhase
{
    Scanning,
    Copying,
    Moving,
    Verifying,
    RemovingOriginals,
    Recycling,
    Deleting,
    Cancelling
}

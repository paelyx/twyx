namespace Paelyx.Twyx.Application.Operations;

// The adapter retains the verified originals, never a new listing of the interrupted move.
public interface IMoveRemainder
{
    FileOperationResult? Verify(CancellationToken token);
    FileOperationResult ResumeMove(string destination, Action<FileOperationProgress> report, CancellationToken token);
}

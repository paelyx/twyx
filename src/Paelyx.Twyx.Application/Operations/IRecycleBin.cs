namespace Paelyx.Twyx.Application.Operations;

public interface IRecycleBin
{
    FileOperationResult Recycle(DeletionTarget target, CancellationToken token);
}

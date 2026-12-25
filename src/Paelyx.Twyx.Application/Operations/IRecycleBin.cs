namespace Paelyx.Twyx.Application.Operations;

public interface IRecycleBin
{
    FileOperationResult Recycle(string targetPath, CancellationToken token);
}

namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchTransferTarget(
    BatchEffectiveTarget Target,
    string DestinationPath,
    FileIdentityToken? SourceIdentity = null,
    IMoveRemainder? MoveRemainder = null)
{
    public string SourcePath => Target.SourcePath;
    public bool IsDirectory => Target.IsDirectory;
}

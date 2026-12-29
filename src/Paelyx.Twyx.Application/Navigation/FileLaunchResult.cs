namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct FileLaunchResult(FileLaunchError? Error)
{
    public static FileLaunchResult Success { get; } = new((FileLaunchError?)null);
    public static FileLaunchResult Failure(FileLaunchError error) => new(error);
    public bool Succeeded => Error is null;
}

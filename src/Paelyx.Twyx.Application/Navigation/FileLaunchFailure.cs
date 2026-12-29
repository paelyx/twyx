namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct FileLaunchFailure(string Name, FileLaunchError Error);

using Paelyx.Twyx.Application.Navigation.Loading;

namespace Paelyx.Twyx.Application.Navigation;

internal readonly record struct OpenTarget(
    DirectoryReadRequest? DirectoryRead,
    FileLaunchRequest? FileLaunch)
{
    public static OpenTarget None { get; }
    public static OpenTarget Directory(DirectoryReadRequest request) => new(request, null);
    public static OpenTarget File(FileLaunchRequest request) => new(null, request);
}

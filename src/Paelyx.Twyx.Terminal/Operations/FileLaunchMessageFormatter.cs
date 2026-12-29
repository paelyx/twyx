using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Operations;

internal static class FileLaunchMessageFormatter
{
    public static (string Title, string Message) FormatFailure(FileLaunchFailure failure)
    {
        var reason = failure.Error switch
        {
            FileLaunchError.NoAssociation => "No application is associated with this file type.",
            FileLaunchError.NotFound => "The file could not be found.",
            FileLaunchError.AccessDenied => "Access denied.",
            _ => "Windows could not open the file."
        };

        return ("Open File", $"Cannot open \"{failure.Name}\". {reason}");
    }
}

using Paelyx.Twyx.Application.Navigation.Loading;

namespace Paelyx.Twyx.Application.Navigation;

internal readonly record struct TabCommandResult(
    bool Changed,
    DirectoryReadRequest? ReadRequest = null,
    DirectoryPane? NewPane = null,
    bool PinRejected = false);

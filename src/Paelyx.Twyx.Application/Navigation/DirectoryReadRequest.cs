namespace Paelyx.Twyx.Application.Navigation;

internal sealed class DirectoryReadRequest(string path, Action<DirectoryReadRequest, DirectoryListing> complete)
{
    public string Path { get; } = path;

    public void Complete(DirectoryListing listing) => complete(this, listing);
}

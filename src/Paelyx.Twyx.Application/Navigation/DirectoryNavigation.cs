using Paelyx.Twyx.Application.Navigation.Loading;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class DirectoryNavigation
{
    public DirectoryPane Left { get; }
    public DirectoryPane Right { get; }
    public DirectoryPane Active { get; private set; }
    public DirectoryPane Inactive => Active == Left ? Right : Left;
    public DirectoryReadRequest InitialRead { get; }

    public DirectoryNavigation(string path)
    {
        InitialRead = new DirectoryReadRequest(path, CompleteInitialRead);
        Left = new DirectoryPane(InitialRead);
        Right = new DirectoryPane(InitialRead);
        Active = Left;
    }

    private bool CompleteInitialRead(DirectoryReadRequest request, DirectoryListing listing)
    {
        var leftChanged = Left.Complete(request, listing);
        var rightChanged = Right.Complete(request, listing);
        return leftChanged || rightChanged;
    }

    public DirectoryReadRequest? Execute(NavigationCommand command, int rows)
    {
        if (command == NavigationCommand.SwitchPane)
        {
            Active = Active == Left ? Right : Left;
            return null;
        }

        return Active.Navigate(command, rows);
    }

    public void Resize(int rows)
    {
        Left.EnsureVisible(rows);
        Right.EnsureVisible(rows);
    }
}

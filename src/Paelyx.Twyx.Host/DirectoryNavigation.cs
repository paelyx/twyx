namespace Paelyx.Twyx.Host;

internal sealed class DirectoryNavigation
{
    public DirectoryPane Left { get; }
    public DirectoryPane Right { get; }
    public DirectoryPane Active { get; private set; }

    public DirectoryNavigation(string path)
    {
        Left = new DirectoryPane(path);
        Right = new DirectoryPane(path);
        Active = Left;
    }

    public DirectoryRead InitialRead() => new(Left.Path, listing =>
    {
        Left.Complete(listing);
        Right.Complete(listing);
    });

    public DirectoryRead? Execute(NavigationCommand command, int rows)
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

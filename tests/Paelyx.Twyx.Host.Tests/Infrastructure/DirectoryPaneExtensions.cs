using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Host.Tests.Infrastructure;

internal static class DirectoryPaneExtensions
{
    public static (int? Cursor, int Top) Position(this DirectoryPane pane) => (pane.Cursor, pane.Top);
}

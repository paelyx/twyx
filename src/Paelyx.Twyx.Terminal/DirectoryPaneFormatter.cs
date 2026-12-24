using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal;

internal static class DirectoryPaneFormatter
{
    public static string Title(DirectoryPane pane, int maxWidth) =>
        pane.OpenError is { } error
            ? TerminalText.Clip(ErrorMessage(error), maxWidth)
            : TerminalText.Clip(pane.LoadingPath ?? pane.Path, maxWidth, keepEnd: true);

    public static string? Status(DirectoryPane pane) => pane switch
    {
        { LoadingPath: not null } => "Loading…",
        { ReadError: { } error } => ErrorMessage(error),
        { EntryCount: 0 } => "Directory is empty",
        _ => null
    };

    public static string Entry(DirectoryEntry entry, int width, bool selected)
    {
        var suffix = entry.IsDirectory ? "\\" : "";
        var name = TerminalText.Clip(entry.Name, width - 1 - suffix.Length) + suffix;
        if (!selected)
            return name;

        var padding = width - 1 - TerminalText.MeasureColumns(name);
        return " " + name + new string(' ', padding);
    }

    private static string ErrorMessage(DirectoryReadError error) =>
        error == DirectoryReadError.AccessDenied ? "Access denied" : "Could not read directory";
}

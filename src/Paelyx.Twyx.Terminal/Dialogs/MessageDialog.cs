using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class MessageDialog : TwyxDialog
{
    private const int PathsPerPage = 64;

    private MessageDialog(
        string title,
        IReadOnlyList<string> wrappedLines,
        int width,
        int height,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands)
        : base(title, width, height, settings, availableCommands)
    {
        var okButton = new Button { Text = "OK" };
        okButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            App?.RequestStop();
        };

        AddMessage(wrappedLines, height);
        AddActionButton(okButton);

        IsRunningChanged += (_, args) =>
        {
            if (args.Value)
                okButton.SetFocus();
        };
    }

    public static void Show(
        IApplication app,
        string title,
        string message,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null,
        IReadOnlyList<string>? paths = null)
    {
        var width = ComputeWidth(app, preferredMax: 78, minWidth: 24);
        var innerWidth = Math.Max(10, width - 6);
        var page = 0;
        var lastPage = Math.Max(0, (paths?.Count ?? 0) - 1) / PathsPerPage;
        while (true)
        {
            var lines = page == 0 ? TerminalText.Wrap(message, innerWidth) : new List<string>();
            if (paths is not null)
            {
                var start = page * PathsPerPage;
                var end = Math.Min(start + PathsPerPage, paths.Count);
                for (var i = start; i < end; i++)
                    TerminalText.AppendWrappedLine(lines, paths[i], innerWidth);
            }

            var caption = lastPage == 0 ? title : $"{title} ({page + 1}/{lastPage + 1})";
            using var dialog = new MessageDialog(
                caption,
                lines,
                width,
                ComputeHeight(app, lines.Count),
                settings,
                availableCommands);
            var nextPage = page;
            if (page > 0)
                AddPageButton("Prev", page - 1);
            if (page < lastPage)
                AddPageButton("Next", page + 1);

            app.Run(dialog);
            if (nextPage == page)
                return;
            page = nextPage;

            void AddPageButton(string label, int target)
            {
                var button = new Button { Text = label };
                button.Accepting += (_, args) =>
                {
                    args.Handled = true;
                    nextPage = target;
                    app.RequestStop();
                };
                dialog.AddActionButton(button);
            }
        }
    }
}

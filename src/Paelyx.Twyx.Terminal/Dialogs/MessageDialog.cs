using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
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
            RequestClose();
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
        var lastPage = Math.Max(0, (paths?.Count ?? 0) - 1) / PathsPerPage;
        ShowPages(app, title, settings, availableCommands, lastPage, (page, width) =>
        {
            var lines = page == 0 ? TerminalText.Wrap(message, width) : new List<string>();
            if (paths is not null)
            {
                var start = page * PathsPerPage;
                var end = Math.Min(start + PathsPerPage, paths.Count);
                for (var i = start; i < end; i++)
                    TerminalText.AppendWrappedLine(lines, paths[i], width);
            }
            return lines;
        });
    }

    public static bool ShowBatch(IApplication app, BatchExecutionResult batch, TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands, string? warning = null, bool canRestoreCut = false)
    {
        var (title, body) = OperationMessageFormatter.FormatBatchReport(batch);
        var pages = new BatchReportPages(batch);
        return ShowPages(app, title, settings, availableCommands, pages.Count - 1, (page, width) =>
        {
            var lines = TerminalText.Wrap(warning is null ? body : $"{warning}\n\n{body}", width);
            foreach (var line in pages.Render(page))
                TerminalText.AppendWrappedLine(lines, line, width);
            return lines;
        }, canRestoreCut);
    }

    private static bool ShowPages(IApplication app, string title, TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands, int lastPage, Func<int, int, List<string>> render,
        bool canRestoreCut = false)
    {
        var width = ComputeWidth(app, preferredMax: 78, minWidth: 24);
        var innerWidth = Math.Max(10, width - 6);
        var page = 0;
        while (true)
        {
            var lines = render(page, innerWidth);

            var caption = lastPage == 0 ? title : $"{title} ({page + 1}/{lastPage + 1})";
            using var dialog = new MessageDialog(
                caption,
                lines,
                width,
                ComputeHeight(app, lines.Count),
                settings,
                availableCommands);
            var nextPage = page;
            var restore = false;
            if (page > 0)
                AddButton("Prev", () => nextPage = page - 1);
            if (page < lastPage)
                AddButton("Next", () => nextPage = page + 1);
            if (canRestoreCut)
                AddButton("Restore cut", () => restore = true);

            app.Run(dialog);
            if (nextPage == page)
                return restore;
            page = nextPage;

            void AddButton(string label, Action accept)
            {
                var button = new Button { Text = label };
                button.Accepting += (_, args) =>
                {
                    args.Handled = true;
                    accept();
                    dialog.RequestClose();
                };
                dialog.AddActionButton(button);
            }
        }
    }
}

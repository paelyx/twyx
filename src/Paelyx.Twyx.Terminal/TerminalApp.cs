using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Runtime;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Terminal;

public static class TerminalApp
{
    private static readonly HashSet<FileCommand> ImplementedCommands =
    [
        FileCommand.Rename,
        FileCommand.Copy,
        FileCommand.Move,
        FileCommand.NewFolder,
        FileCommand.Recycle,
        FileCommand.DeletePermanently,
        FileCommand.NewFile
    ];

    public static void Run(
        NavigationSession session,
        TerminalSettings? settings = null,
        IFileOperations? operations = null,
        IRecycleBin? recycleBin = null)
    {
        var effectiveSettings = settings ?? TerminalSettings.Default;
        var availableCommands = ResolveAvailableCommands(operations, recycleBin);

        using var wakeup = new UiWakeup();
        var useConsole = OperatingSystem.IsWindows() && !Console.IsInputRedirected;
        using var app = useConsole
            ? TerminalGuiFactory.Create(new AnsiComponentFactory(new ConsoleInput(wakeup.Signal), new PaneOutput()))
            : GuiApplication.Create();

        app.AnsiStartupGate = new();
        app.Init();
        if (app.Driver is { SupportsTrueColor: true } driver)
            driver.Force16Colors = false;

        using var window = new MainWindow(session, TerminalTheme.Default, effectiveSettings, availableCommands);
        using var coordinator = operations is not null
            ? new OperationCoordinator(app, session, window, effectiveSettings, operations, recycleBin, action => wakeup.Post(app, action))
            : null;
        // The session stops posting callbacks before the window and app are disposed.
        // ReSharper disable AccessToDisposedClosure

        app.Keyboard.KeyBindings.Clear();
        app.Keyboard.KeyDown += (_, key) =>
        {
            if (!ReferenceEquals(app.TopRunnableView, window))
                return;

            if (KeyboardInput.IsQuit(key))
            {
                key.Handled = true;
                if (coordinator is not null)
                    coordinator.HandleQuitRequest();
                else
                    app.RequestStop();
                return;
            }

            if (KeyboardInput.GetNavigationCommand(key) is { } command &&
                !(KeyboardInput.IsSortCommand(command) &&
                  coordinator is not null &&
                  KeyboardInput.GetFileCommand(key, effectiveSettings.KeyBindings) is { } boundCommand &&
                  (boundCommand == FileCommand.CancelOperation || availableCommands.Contains(boundCommand))))
            {
                key.Handled = true;
                _ = session.ExecuteAsync(command);
                return;
            }

            if (coordinator is not null &&
                KeyboardInput.GetFileCommand(key, effectiveSettings.KeyBindings) is { } fileCommand &&
                (fileCommand == FileCommand.CancelOperation || availableCommands.Contains(fileCommand)))
            {
                key.Handled = true;
                coordinator.HandleCommand(fileCommand);
            }
        };

        window.DrawComplete += OnFirstDraw;
        using (session)
        {
            if (useConsole)
                wakeup.Run(app, window);
            else
                app.Run(window);
        }

        return;

        void OnFirstDraw(object? sender, DrawEventArgs args)
        {
            window.DrawComplete -= OnFirstDraw;
            _ = session.StartAsync(action => wakeup.Post(app, action), window.NavigationChanged);

            if (effectiveSettings.Warning is { } warning)
            {
                wakeup.Post(app, () =>
                {
                    var suffix = warning.UsedDefaults
                        ? "\n\nDefault settings will be used."
                        : "";
                    void ShowWarning() => MessageDialog.Show(
                        app,
                        "Settings Warning",
                        $"Settings warning for:\n{warning.Path}\n\nReason: {warning.Reason}{suffix}");

                    if (coordinator is not null)
                        coordinator.RunModal(ShowWarning);
                    else
                    {
                        ShowWarning();
                        window.RequestFullRedraw();
                    }
                });
            }
        }
        // ReSharper restore AccessToDisposedClosure
    }

    private static HashSet<FileCommand> ResolveAvailableCommands(IFileOperations? operations, IRecycleBin? recycleBin)
    {
        var available = new HashSet<FileCommand>();
        if (operations is null)
            return available;

        foreach (var cmd in ImplementedCommands)
        {
            if (cmd == FileCommand.Recycle && recycleBin is null)
                continue;
            available.Add(cmd);
        }

        return available;
    }
}

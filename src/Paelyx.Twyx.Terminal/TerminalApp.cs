using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Runtime;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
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
        if (session.SupportsGoToPath)
            availableCommands.Add(FileCommand.GoToPath);

        var theme = TerminalTheme.FromPalette(effectiveSettings.Colors);
        using var wakeup = new UiWakeup();
        var useConsole = OperatingSystem.IsWindows() && !Console.IsInputRedirected;
        using var app = useConsole
            ? TerminalGuiFactory.Create(new AnsiComponentFactory(new ConsoleInput(wakeup.Signal), new PaneOutput(theme)))
            : GuiApplication.Create();

        app.AnsiStartupGate = new();
        app.Init();
        if (app.Driver is { SupportsTrueColor: true } driver)
            driver.Force16Colors = false;

        using var window = new MainWindow(session, theme, effectiveSettings, availableCommands);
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

            HandleMainWindowKeyDown(
                key,
                effectiveSettings.KeyBindings,
                availableCommands,
                coordinator is not null,
                () =>
                {
                    if (coordinator is not null)
                        coordinator.HandleQuitRequest();
                    else
                        app.RequestStop();
                },
                command => _ = session.ExecuteAsync(command),
                fileCommand =>
                {
                    if (fileCommand == FileCommand.GoToPath)
                        RunModal(() => GoToPathDialog.Show(app, session));
                    else
                        coordinator?.HandleCommand(fileCommand);
                },
                session.DriveBar.IsSelecting,
                side => _ = session.BeginDriveSelectionAsync(side),
                session.MoveDriveSelection,
                () => _ = session.ConfirmDriveSelectionAsync(),
                letter => _ = session.ConfirmDriveLetterAsync(letter),
                session.CancelDriveSelection,
                window.IsDriveBarVisible);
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

        void RunModal(Action show)
        {
            if (coordinator is not null)
                coordinator.RunModal(show);
            else
            {
                show();
                window.RequestFullRedraw();
            }
        }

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

                    RunModal(ShowWarning);
                });
            }
        }
        // ReSharper restore AccessToDisposedClosure
    }

    internal static void HandleMainWindowKeyDown(
        Key key,
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> availableCommands,
        bool hasCoordinator,
        Action onQuit,
        Action<NavigationCommand> onNavigation,
        Action<FileCommand> onFileCommand,
        bool isSelectingDrive = false,
        Action<PaneSide>? onBeginDriveSelection = null,
        Action<int>? onMoveDriveSelection = null,
        Action? onConfirmDriveSelection = null,
        Action<char>? onConfirmDriveLetter = null,
        Action? onCancelDriveSelection = null,
        bool canSelectDrive = true)
    {
        if (KeyboardInput.IsQuit(key))
        {
            key.Handled = true;
            onQuit();
            return;
        }

        if (KeyboardInput.GetDriveSelectorSide(key) is { } side)
        {
            key.Handled = true;
            if (canSelectDrive)
                onBeginDriveSelection?.Invoke(side);
            return;
        }

        if (isSelectingDrive && canSelectDrive)
        {
            key.Handled = true;
            if (!key.IsCtrl && !key.IsAlt && !key.IsShift)
            {
                switch (key.KeyCode)
                {
                    case KeyCode.Esc:
                        onCancelDriveSelection?.Invoke();
                        return;
                    case KeyCode.CursorLeft:
                        onMoveDriveSelection?.Invoke(-1);
                        return;
                    case KeyCode.CursorRight:
                        onMoveDriveSelection?.Invoke(1);
                        return;
                    case KeyCode.Enter:
                        onConfirmDriveSelection?.Invoke();
                        return;
                }

                if (KeyboardInput.GetDriveLetter(key) is char letter)
                    onConfirmDriveLetter?.Invoke(letter);
            }

            return;
        }

        if (KeyboardInput.GetNavigationCommand(key) is { } command)
        {
            key.Handled = true;
            onNavigation(command);
            return;
        }

        if (KeyboardInput.GetFileCommand(key, bindings) is { } fileCommand &&
            (fileCommand == FileCommand.GoToPath || hasCoordinator) &&
            (fileCommand == FileCommand.CancelOperation || availableCommands.Contains(fileCommand)))
        {
            key.Handled = true;
            onFileCommand(fileCommand);
        }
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

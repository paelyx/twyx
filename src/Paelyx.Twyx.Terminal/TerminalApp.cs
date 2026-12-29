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
        TerminalSettings settings,
        IFileOperations? operations = null,
        IRecycleBin? recycleBin = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var availableCommands = ResolveAvailableCommands(operations, recycleBin);
        if (session.SupportsGoToPath)
            availableCommands.Add(FileCommand.GoToPath);

        var theme = TerminalTheme.FromPalette(settings.Colors);
        using var wakeup = new UiWakeup();
        var useConsole = OperatingSystem.IsWindows() && !Console.IsInputRedirected;
        using var app = useConsole
            ? TerminalGuiFactory.Create(new ConsoleComponentFactory(wakeup.Signal, theme))
            : GuiApplication.Create();

        app.AnsiStartupGate = new();
        app.Init();
        if (app.Driver is { SupportsTrueColor: true } driver)
            driver.Force16Colors = false;

        using var window = new MainWindow(session, theme, settings, availableCommands);
        var closed = false;
        var modals = new ModalDialogHost(window.RequestFullRedraw);
        using var coordinator = operations is not null
            ? new OperationCoordinator(app, session, window, settings, operations, recycleBin, action => wakeup.Post(app, action), availableCommands, modals)
            : null;
        // The session stops posting callbacks before the window and app are disposed.
        // ReSharper disable AccessToDisposedClosure

        app.Keyboard.KeyBindings.Clear();
        AttachMainWindowKeyDown(
            app,
            window,
            key => HandleMainWindowKeyDown(
                key,
                settings.KeyBindings,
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
                        RunModal(() => GoToPathDialog.Show(app, session, settings, availableCommands));
                    else
                        coordinator?.HandleCommand(fileCommand);
                },
                session.DriveBar.IsSelecting,
                side => _ = session.BeginDriveSelectionAsync(side),
                session.MoveDriveSelection,
                () => _ = session.ConfirmDriveSelectionAsync(),
                letter => _ = session.ConfirmDriveLetterAsync(letter),
                session.CancelDriveSelection,
                window.IsDriveBarVisible,
                () => RunModal(() => KeybindingsHelpDialog.Show(app, settings, availableCommands)),
                session.Active.IsFilterActive,
                settings.TypeToFilter,
                text => _ = session.AppendFilterText(text),
                () => _ = session.DeleteFilterGrapheme(),
                () => _ = session.ClearFilter(),
                session.SelectDriveByPosition));

        window.DrawComplete += OnFirstDraw;
        using (session)
        {
            try
            {
                if (useConsole)
                    wakeup.Run(app, window);
                else
                    app.Run(window);
            }
            finally
            {
                closed = true;
            }
        }

        return;

        void RunModal(Action show)
        {
            if (coordinator is not null)
                coordinator.RunModal(show);
            else
                modals.Run(show);
        }

        void HandleFileLaunchFailed(FileLaunchFailure failure) =>
            DispatchFileLaunchFailure(
                failure,
                modals,
                () => closed,
                (title, message) => RunModal(() => MessageDialog.Show(app, title, message, settings, availableCommands)));

        void OnFirstDraw(object? sender, DrawEventArgs args)
        {
            window.DrawComplete -= OnFirstDraw;
            _ = session.StartAsync(
                action => wakeup.Post(app, action),
                window.NavigationChanged,
                HandleFileLaunchFailed);

            if (settings.Warning is { } warning)
            {
                wakeup.Post(app, () =>
                {
                    if (closed)
                        return;

                    var suffix = warning.UsedDefaults
                        ? "\n\nDefault settings will be used."
                        : "";
                    void ShowWarning() => MessageDialog.Show(
                        app,
                        "Settings Warning",
                        $"Settings warning for:\n{warning.Path}\n\nReason:\n{warning.Reason}{suffix}",
                        settings,
                        availableCommands);

                    modals.EnqueueOrRun(() =>
                    {
                        if (!closed)
                            RunModal(ShowWarning);
                    });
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
        bool canSelectDrive = true,
        Action? onShowKeybindings = null,
        bool isFilterActive = false,
        bool typeToFilter = false,
        Action<string>? onFilterText = null,
        Action? onFilterBackspace = null,
        Action? onFilterClear = null,
        Action<int>? onSelectDriveByPosition = null)
    {
        var resolution = MainWindowInputResolver.Resolve(
            key,
            bindings,
            availableCommands,
            hasCoordinator,
            isSelectingDrive,
            canSelectDrive,
            isFilterActive,
            typeToFilter);

        if (!resolution.IsHandled)
            return;

        key.Handled = true;
        switch (resolution.Kind)
        {
            case MainWindowResolutionKind.Quit:
                onQuit();
                break;
            case MainWindowResolutionKind.ShowKeybindings:
                onShowKeybindings?.Invoke();
                break;
            case MainWindowResolutionKind.BeginDriveSelection:
                onBeginDriveSelection?.Invoke(resolution.DriveSide!.Value);
                break;
            case MainWindowResolutionKind.MoveDriveSelection:
                onMoveDriveSelection?.Invoke(resolution.DriveDelta);
                break;
            case MainWindowResolutionKind.SelectDriveByPosition:
                onSelectDriveByPosition?.Invoke(resolution.DrivePosition);
                break;
            case MainWindowResolutionKind.ConfirmDriveSelection:
                onConfirmDriveSelection?.Invoke();
                break;
            case MainWindowResolutionKind.ConfirmDriveLetter:
                onConfirmDriveLetter?.Invoke(resolution.DriveLetter!.Value);
                break;
            case MainWindowResolutionKind.CancelDriveSelection:
                onCancelDriveSelection?.Invoke();
                break;
            case MainWindowResolutionKind.Navigation:
                onNavigation(resolution.Navigation!.Value);
                break;
            case MainWindowResolutionKind.FileCommand:
                onFileCommand(resolution.FileCommand!.Value);
                break;
            case MainWindowResolutionKind.FilterText:
                onFilterText?.Invoke(resolution.FilterText!);
                break;
            case MainWindowResolutionKind.FilterBackspace:
                onFilterBackspace?.Invoke();
                break;
            case MainWindowResolutionKind.FilterClear:
                onFilterClear?.Invoke();
                break;
        }
    }

    internal static void AttachMainWindowKeyDown(
        global::Terminal.Gui.App.IApplication app,
        MainWindow window,
        Action<Key> dispatch) =>
        app.Keyboard.KeyDown += (_, key) =>
        {
            if (!ReferenceEquals(app.TopRunnableView, window))
                return;

            dispatch(key);
        };

    internal static void DispatchFileLaunchFailure(
        FileLaunchFailure failure,
        ModalDialogHost modals,
        Func<bool> isClosed,
        Action<string, string> showMessage)
    {
        if (isClosed())
            return;

        modals.EnqueueOrRun(() =>
        {
            if (isClosed())
                return;

            var (title, message) = FileLaunchMessageFormatter.FormatFailure(failure);
            showMessage(title, message);
        });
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

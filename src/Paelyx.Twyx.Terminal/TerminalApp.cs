using Paelyx.Twyx.Application.Favorites;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Clipboard;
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

    public static TabSnapshot Run(
        NavigationSession session,
        TerminalSettings settings,
        IFileOperations? operations = null,
        IRecycleBin? recycleBin = null,
        IClipboardWriter? clipboard = null,
        IFavoritesStore? favoritesStore = null,
        TabStoreError? tabLoadError = null,
        IFileClipboard? fileClipboard = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var availableCommands = ResolveAvailableCommands(operations, recycleBin);
        if (session.SupportsGoToPath)
            availableCommands.Add(FileCommand.GoToPath);
        if (favoritesStore is not null)
        {
            availableCommands.Add(FileCommand.ShowFavorites);
            availableCommands.Add(FileCommand.AddFavorite);
        }
        if (operations is not null && fileClipboard is not null)
        {
            availableCommands.Add(FileCommand.CopyFiles);
            availableCommands.Add(FileCommand.CutFiles);
            availableCommands.Add(FileCommand.PasteFiles);
        }
        availableCommands.Add(FileCommand.CopyFullPath);
        availableCommands.Add(FileCommand.CopyName);

        var clipboardWriter = clipboard ?? (fileClipboard as WindowsFileClipboard)?.TextWriter ?? new WindowsClipboardWriter();
        var theme = TerminalTheme.FromPalette(settings.Colors);
        using var wakeup = new UiWakeup();
        var useConsole = OperatingSystem.IsWindows() && !Console.IsInputRedirected;
        var output = useConsole ? new PaneOutput(CursorEdges.Resolve(
            Environment.GetEnvironmentVariable("TERM_PROGRAM"),
            Environment.GetEnvironmentVariable("TWYX_CURSOR_STYLE"),
            Environment.GetEnvironmentVariable("WT_SESSION"))) : null;
        using var app = output is not null
            ? TerminalGuiFactory.Create(new ConsoleComponentFactory(wakeup.Signal, output))
            : GuiApplication.Create();

        if (output is not null)
            output.CollectHighlights = frame => frame.Collect(app);

        app.AnsiStartupGate = new();
        app.Init();
        if (app.Driver is { SupportsTrueColor: true } driver)
            driver.Force16Colors = false;

        using var window = new MainWindow(session, theme, settings, availableCommands);
        var closed = false;
        var modals = new ModalDialogHost(window.RequestFullRedraw);
        using var footerStatus = new FooterStatusController(app, session, window, settings);
        using var clipboardRunner = new ClipboardCopyRunner(
            clipboardWriter,
            action => wakeup.Post(app, action),
            outcome =>
            {
                if (!closed)
                    footerStatus.ShowTransient(
                        ClipboardMessageFormatter.FormatOutcome(outcome),
                        protect: outcome.Result != ClipboardWriteResult.Success);
            });
        using var favoritesRunner = favoritesStore is not null
            ? new FavoritesRunner(favoritesStore, action => wakeup.Post(app, action))
            : null;
        using var coordinator = operations is not null
            ? new OperationCoordinator(app, session, window, settings, operations, recycleBin, action => wakeup.Post(app, action), footerStatus,
                availableCommands, modals, fileClipboard, clipboardRunner.Queue)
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
                    else if (fileCommand == FileCommand.ShowFavorites && favoritesRunner is not null)
                    {
                        if (FavoritesDialog.CanClose(settings.KeyBindings))
                            RunModal(() => FavoritesDialog.Show(app, session, favoritesRunner, settings, availableCommands));
                        else
                            footerStatus.ShowTransient(
                                "Cannot open favorites: bind dialogCancel in settings.json.",
                                protect: true);
                    }
                    else if (fileCommand == FileCommand.AddFavorite)
                        TriggerAddFavorite();
                    else if (fileCommand == FileCommand.CopyFullPath)
                        TriggerClipboardCopy(ClipboardCopyKind.FullPath);
                    else if (fileCommand == FileCommand.CopyName)
                        TriggerClipboardCopy(ClipboardCopyKind.Name);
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
                ShowHelpFromMainWindow,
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

                return session.CaptureTabs();
            }
            finally
            {
                closed = true;
                favoritesRunner?.DetachUi();
            }
        }

        void TriggerAddFavorite()
        {
            if (closed || favoritesRunner is null)
                return;

            if (FavoriteTargetResolver.CaptureTarget(session) is not { } targetPath)
                return;

            favoritesRunner.EnqueueAdd(targetPath, outcome =>
            {
                if (!closed)
                {
                    footerStatus.ShowTransient(
                        FavoritesMessageFormatter.FormatAddOutcome(outcome),
                        protect: outcome.Error is not null && outcome.Error != FavoriteError.AlreadyExists);
                }
            });
        }

        void RunModal(Action show)
        {
            if (coordinator is not null)
                coordinator.RunModal(show);
            else
                modals.Run(show);
        }

        void TriggerClipboardCopy(ClipboardCopyKind kind)
        {
            if (closed)
                return;

            if (EntryClipboardCopy.CaptureTarget(session, kind) is { } request)
                clipboardRunner.Enqueue(request);
        }

        void ShowHelpFromMainWindow()
        {
            ClipboardCopyRequest? copyPathTarget = null;
            ClipboardCopyRequest? copyNameTarget = null;
            if (!session.DriveBar.IsSelecting)
            {
                var context = session.Active.IsFilterActive ? InputContext.Filter : InputContext.Pane;
                if (IsCopyActionAvailable(settings.KeyBindings, availableCommands, context, KeyAction.CopyFullPath, FileCommand.CopyFullPath))
                    copyPathTarget = EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.FullPath);
                if (IsCopyActionAvailable(settings.KeyBindings, availableCommands, context, KeyAction.CopyName, FileCommand.CopyName))
                    copyNameTarget = EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.Name);
            }

            ClipboardCopyKind? selectedCopy = null;
            RunModal(() => selectedCopy = KeybindingsHelpDialog.Show(
                app,
                settings,
                availableCommands,
                copyPathTarget.HasValue,
                copyNameTarget.HasValue));

            if (closed)
                return;

            var selectedRequest = selectedCopy switch
            {
                ClipboardCopyKind.FullPath => copyPathTarget,
                ClipboardCopyKind.Name => copyNameTarget,
                _ => null
            };
            if (selectedRequest is { } request)
                clipboardRunner.Enqueue(request);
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
                HandleFileLaunchFailed,
                onPinRejected: () => footerStatus.ShowTransient("Cannot pin folder. The path cannot be saved safely.", protect: true));

            if (settings.Warning is { } warning)
            {
                var suffix = warning.UsedDefaults ? "\n\nDefault settings will be used." : "";
                PostWarning("Settings Warning", $"Settings warning for:\n{warning.Path}\n\nReason:\n{warning.Reason}{suffix}");
            }

            if (tabLoadError is { } error)
                PostWarning("Pinned Tabs Warning", TabStoreMessages.LoadFailed(error));
        }

        void PostWarning(string title, string message)
        {
            wakeup.Post(app, () =>
            {
                if (closed)
                    return;

                modals.EnqueueOrRun(() =>
                {
                    if (!closed)
                        RunModal(() => MessageDialog.Show(app, title, message, settings, availableCommands));
                });
            });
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

    internal static bool IsCopyActionAvailable(
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> availableCommands,
        InputContext context,
        KeyAction action,
        FileCommand command) =>
        availableCommands.Contains(command) && bindings.GetGestures(context, action).Count > 0;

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

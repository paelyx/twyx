using System.Collections.ObjectModel;
using System.Drawing;
using System.Text;
using Paelyx.Twyx.Application.Favorites;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class FavoritesDialog : TwyxDialog
{
    private readonly NavigationSession _session;
    private readonly FavoritesRunner _runner;
    private readonly CancellationTokenSource _loadCancellation = new();
    private readonly ListView _list;
    private ObservableCollection<string> _rowTexts = [];
    private readonly Label _emptyLabel;
    private readonly ListView _detailList;
    private readonly Label _statusLabel;
    private readonly Label _helpLabel;
    private readonly TextField _renameField;

    private PathNavigation? _navigation;
    private IApplication? _subscribedApp;
    private Favorite[] _favorites = [];
    private int _listWidth;
    private int _viewportHeight;
    private int _nameColWidth = 8;
    private int _gutterWidth = 2;
    private int _pathColWidth = 1;
    private int _detailRows;
    private string? _detailPath;
    private int _detailWrapWidth;
    private bool _detailOverflow;
    private bool _loading;
    private bool _loadFailed;
    private bool _reloadRequired;
    private string? _loadErrorText;
    private bool _opening;
    private bool _saving;
    private bool _isRenaming;
    private string? _renameTargetPath;
    private string? _renameOriginalName;
    private int _renameTargetIndex = -1;
    private int _renameSavedTop;
    private long _renameOperationId;
    private bool _closed;

    protected override bool AllowListCloseConfirm => false;

    internal static bool CanClose(CommandKeyBindings bindings) =>
        bindings.GetGestures(InputContext.FavoritesList, KeyAction.DialogCancel).Count > 0;

    internal FavoritesDialog(
        NavigationSession session,
        FavoritesRunner runner,
        TerminalSettings settings,
        int width,
        int height,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base("Favorite Folders", width, height, settings, availableCommands)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _listWidth = Math.Max(8, width - 6);

        _list = CreateScrollableList([]);
        _list.X = 1;
        _list.Y = 1;
        _list.Width = Dim.Fill(1);
        _list.Height = Dim.Fill(2);
        _list.SetSource(_rowTexts);

        _emptyLabel = CreateLabel(1, 1);
        _emptyLabel.Height = Dim.Fill(2);
        _emptyLabel.CanFocus = false;
        _emptyLabel.SetScheme(DialogTheme.Help);

        _detailList = CreateScrollableList([]);
        _detailList.X = 1;
        _detailList.Y = Pos.AnchorEnd(3);
        _detailList.Width = Dim.Fill(1);
        _detailList.Height = 0;
        _detailList.Visible = false;
        _detailList.CanFocus = false;
        _detailList.SetScheme(DialogTheme.List with { Normal = DialogTheme.Title, Active = DialogTheme.Title });

        _statusLabel = CreateLabel(1, Pos.AnchorEnd(2));
        _statusLabel.Height = 1;
        _statusLabel.CanFocus = false;
        _statusLabel.SetScheme(DialogTheme.Caption);

        _helpLabel = CreateLabel(1, Pos.AnchorEnd(1));
        _helpLabel.Height = 1;
        _helpLabel.CanFocus = false;
        _helpLabel.SetScheme(DialogTheme.Help);

        _renameField = new TextField
        {
            X = 1,
            Y = 1,
            Width = 8,
            Height = 1,
            Visible = false,
            CanFocus = false,
            Enabled = false
        };
        ConfigureTextField(_renameField);

        Add(_list, _emptyLabel, _detailList, _statusLabel, _helpLabel, _renameField);

        _list.ValueChanged += (_, _) =>
        {
            if (!_isRenaming && UpdateSelectionDetails())
                UpdateHelp();
        };
        _detailList.HasFocusChanged += (_, _) =>
        {
            if (!_closed)
                UpdateHelp();
        };

        ViewportChanged += (_, _) => HandleLayoutChanged();
        _list.ViewportChanged += (_, _) => HandleLayoutChanged();

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
            {
                StopDialog();
                return;
            }

            SubscribeScreenChanged();
            if (App?.Driver is { } driver)
                ApplyScreenSize(driver.Screen);

            _list.SetFocus();
            StartLoad();
        };
    }

    internal static (int Width, int Height) ComputeDialogSize(Rectangle screen)
    {
        var maxWidth = Math.Max(1, screen.Width);
        var minWidth = Math.Min(28, maxWidth);
        var width = Math.Clamp(Math.Min(84, maxWidth - 4), minWidth, maxWidth);

        var maxHeight = Math.Max(1, screen.Height);
        var minHeight = Math.Min(10, maxHeight);
        var height = Math.Clamp(maxHeight - 4, minHeight, maxHeight);
        return (width, height);
    }

    protected override InputContext ResolveInputContext() =>
        _isRenaming
            ? InputContext.DialogTextField
            : ReferenceEquals(MostFocused, _detailList)
                ? InputContext.DialogList
                : InputContext.FavoritesList;

    protected override bool TryHandleBeforeDispatch(Key key)
    {
        if (_closed)
            return true;

        if (_isRenaming)
        {
            if (_saving)
                return true;

            // Keep caret-to-start behavior consistent with GoToPathDialog when the entire name is selected.
            if (key.KeyCode == KeyCode.CursorLeft &&
                !key.IsCtrl && !key.IsAlt && !key.IsShift &&
                _renameField.SelectedStart >= 0 &&
                _renameField.SelectedText == _renameField.Text)
            {
                _renameField.SelectedStart = -1;
                _renameField.InsertionPoint = 0;
                return true;
            }

            if (Settings.KeyBindings.TryGetAction(InputContext.DialogTextField, key, out var fieldAction))
            {
                // Hold focus inside the inline editor while renaming.
                if (fieldAction is KeyAction.DialogNextControl or KeyAction.DialogPreviousControl)
                    return true;
            }

            return false;
        }

        if (_opening || _saving || _loading)
        {
            var context = ResolveInputContext();
            if (Settings.KeyBindings.TryGetAction(context, key, out var action) &&
                action is KeyAction.DialogCancel or KeyAction.ShowKeybindings or KeyAction.ShowFullPath)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    protected override bool OnFieldSubmitRequested()
    {
        if (!_isRenaming || _closed || _saving || _opening)
            return true;

        CommitRename();
        return true;
    }

    protected override void OnCancelRequested()
    {
        if (_closed)
            return;

        if (_isRenaming)
        {
            if (_saving)
                return;

            CancelRename();
            return;
        }

        CloseDialog();
    }

    protected override bool TryHandleDialogAction(KeyAction action)
    {
        if (_closed || _isRenaming)
            return true;

        switch (action)
        {
            case KeyAction.OpenFavorite:
                HandleOpenOrRetry();
                return true;
            case KeyAction.RenameFavorite:
                BeginRename();
                return true;
            case KeyAction.RemoveFavorite:
                RemoveSelected();
                return true;
            default:
                return false;
        }
    }

    private void StartLoad()
    {
        if (_closed || _loading)
            return;

        _loading = true;
        _loadFailed = false;
        _loadErrorText = null;
        _statusLabel.Text = "Loading…";
        UpdateEmptyState();
        UpdateHelp();
        SetNeedsDraw();

        if (!_runner.EnqueueLoad(OnLoadCompleted, _loadCancellation.Token))
        {
            _loading = false;
            _loadFailed = true;
            _loadErrorText = "Could not load favorites.";
            _statusLabel.Text = _loadErrorText;
            UpdateEmptyState();
            UpdateHelp();
            SetNeedsDraw();
        }
    }

    private void OnLoadCompleted(FavoriteMutationOutcome outcome)
    {
        if (_closed)
            return;

        _loading = false;
        if (outcome.Error is { } error)
        {
            _loadFailed = true;
            _reloadRequired = false;
            _loadErrorText = FavoritesMessageFormatter.FormatError(error, outcome.Detail);
            _favorites = [];
            _rowTexts.Clear();
            _list.SelectedItem = null;
            _statusLabel.Text = "";
            UpdateColumnLayoutAndRows(rebuildAll: true);
            UpdateEmptyState();
            UpdateSelectionDetails();
            UpdateHelp();
            SetNeedsDraw();
            return;
        }

        _loadFailed = false;
        _reloadRequired = false;
        _loadErrorText = null;
        _favorites = [.. outcome.Favorites];
        _statusLabel.Text = "";
        UpdateColumnLayoutAndRows(rebuildAll: true);
        _list.SelectedItem = _favorites.Length > 0 ? 0 : null;
        UpdateSelectionDetails();
        UpdateEmptyState();
        UpdateHelp();
        SetNeedsDraw();
    }

    private void HandleOpenOrRetry()
    {
        if (_opening || _saving || _loading)
            return;

        if (_loadFailed || _reloadRequired)
        {
            StartLoad();
            return;
        }

        if (GetSelectedFavorite() is not { } target)
            return;

        _navigation ??= _session.TryBeginGoToPath();
        if (_navigation is null)
        {
            _statusLabel.Text = "Navigation is unavailable.";
            SetNeedsDraw();
            return;
        }

        _opening = true;
        _statusLabel.Text = "Opening…";
        UpdateHelp();
        SetNeedsDraw();

        _ = _navigation.SubmitDirectoryAsync(target.Path, error =>
        {
            if (_closed)
                return;

            _opening = false;
            if (error is null)
            {
                CloseDialog();
                return;
            }

            _statusLabel.Text = FavoritesMessageFormatter.FormatNavigationError(error.Value);
            UpdateHelp();
            SetNeedsDraw();
        });
    }

    private void BeginRename()
    {
        if (_opening || _saving || _loading || _loadFailed || _reloadRequired)
            return;

        if (_list.SelectedItem is not int index || index < 0 || index >= _favorites.Length)
            return;

        if (Settings.KeyBindings.GetGestures(InputContext.DialogTextField, KeyAction.DialogCancel).Count == 0)
        {
            _statusLabel.Text = "Cannot rename: bind dialogCancel in Dialog text field (settings.json).";
            SetNeedsDraw();
            return;
        }

        var entry = _favorites[index];
        _isRenaming = true;
        _renameTargetPath = entry.Path;
        _renameOriginalName = entry.Name;
        _renameTargetIndex = index;
        _renameSavedTop = _list.Viewport.Top;
        _statusLabel.Text = "";

        _list.EnsureSelectedItemVisible();
        _list.CanFocus = false;
        _detailList.CanFocus = false;

        _renameField.Text = entry.Name;
        _renameField.ReadOnly = false;
        _renameField.Visible = true;
        _renameField.CanFocus = true;
        _renameField.Enabled = true;
        PositionRenameField(index);
        _renameField.SetFocus();
        _renameField.SelectedStart = 0;
        _renameField.InsertionPoint = GraphemeHelper.GetGraphemes(entry.Name).Count();

        UpdateHelp();
        SetNeedsDraw();
    }

    private void CommitRename()
    {
        var targetPath = _renameTargetPath;
        if (targetPath is null)
        {
            CancelRename();
            return;
        }

        if (_reloadRequired)
        {
            _statusLabel.Text = FormatConflictReloadMessage(inRenameEditor: true);
            _renameField.SetFocus();
            UpdateHelp();
            SetNeedsDraw();
            return;
        }

        var draft = _renameField.Text ?? "";
        if (FavoriteNameValidator.Validate(draft) is { } validationError)
        {
            _statusLabel.Text = FavoritesMessageFormatter.FormatError(validationError);
            _renameField.SetFocus();
            SetNeedsDraw();
            return;
        }

        if (string.Equals(draft, _renameOriginalName, StringComparison.Ordinal))
        {
            FinishRename(_renameTargetIndex, refreshRow: false);
            return;
        }

        var operationId = ++_renameOperationId;
        _saving = true;
        _renameField.ReadOnly = true;
        _statusLabel.Text = "Saving…";
        UpdateHelp();
        SetNeedsDraw();

        if (!_runner.EnqueueRename(targetPath, draft, outcome => OnRenameCompleted(outcome, operationId, targetPath)))
        {
            _renameOperationId++;
            _saving = false;
            _renameField.ReadOnly = false;
            _statusLabel.Text = "Could not save favorites.";
            _renameField.SetFocus();
            UpdateHelp();
            SetNeedsDraw();
        }
    }

    private void OnRenameCompleted(FavoriteMutationOutcome outcome, long operationId, string targetPath)
    {
        if (_closed || operationId != _renameOperationId)
            return;

        _saving = false;
        _renameField.ReadOnly = false;
        if (outcome.Error is { } error)
        {
            if (error == FavoriteError.Conflict)
            {
                _reloadRequired = true;
                _statusLabel.Text = FormatConflictReloadMessage(inRenameEditor: true);
            }
            else
            {
                _statusLabel.Text = FavoritesMessageFormatter.FormatError(error, outcome.Detail);
            }

            _renameField.SetFocus();
            UpdateHelp();
            SetNeedsDraw();
            return;
        }

        _favorites = [.. outcome.Favorites];
        var updatedIndex = FavoriteListState.FindIndexByPath(_favorites, targetPath);
        FinishRename(updatedIndex >= 0 ? updatedIndex : null, refreshRow: updatedIndex >= 0);
    }

    private void CancelRename()
    {
        FinishRename(_renameTargetIndex, refreshRow: false);
    }

    private void FinishRename(int? targetIndex, bool refreshRow)
    {
        _saving = false;
        _isRenaming = false;
        _renameTargetPath = null;
        _renameOriginalName = null;
        _renameTargetIndex = -1;
        _statusLabel.Text = "";

        _renameField.ReadOnly = false;
        _renameField.Visible = false;
        _renameField.CanFocus = false;
        _renameField.Enabled = false;

        if (refreshRow && targetIndex is int updatedIndex)
        {
            var previousNameWidth = _nameColWidth;
            var previousDetailRows = _detailRows;
            ComputeColumnLayout();
            if (_nameColWidth != previousNameWidth || _detailRows != previousDetailRows)
            {
                ApplyDetailLayout();
                RebuildAllRows();
            }
            else if (updatedIndex >= 0 && updatedIndex < _rowTexts.Count)
            {
                _rowTexts[updatedIndex] = FormatRow(_favorites[updatedIndex]);
            }
        }

        _list.CanFocus = true;
        if (_favorites.Length > 0)
        {
            var selectedIndex = targetIndex is int idx && idx >= 0 && idx < _favorites.Length
                ? idx
                : Math.Clamp(_list.SelectedItem ?? 0, 0, _favorites.Length - 1);

            _list.SelectedItem = selectedIndex;
            RestoreListTop(_renameSavedTop);
            _list.EnsureSelectedItemVisible();
        }
        else
        {
            _list.SelectedItem = null;
        }

        _list.SetFocus();
        UpdateEmptyState();
        UpdateSelectionDetails();
        _detailList.CanFocus = _detailOverflow;
        if (_reloadRequired)
            _statusLabel.Text = FormatConflictReloadMessage(inRenameEditor: false);
        UpdateHelp();
        SetNeedsDraw();
    }

    private void RemoveSelected()
    {
        if (_opening || _saving || _loading || _loadFailed || _reloadRequired)
            return;

        if (_list.SelectedItem is not int index || index < 0 || index >= _favorites.Length)
            return;

        var targetPath = _favorites[index].Path;
        _saving = true;
        _statusLabel.Text = "Saving…";
        UpdateHelp();
        SetNeedsDraw();

        if (!_runner.EnqueueRemove(targetPath, outcome => OnRemoveCompleted(outcome, targetPath, index)))
        {
            _saving = false;
            _statusLabel.Text = "Could not save favorites.";
            UpdateHelp();
            SetNeedsDraw();
        }
    }

    private void OnRemoveCompleted(FavoriteMutationOutcome outcome, string targetPath, int previousIndex)
    {
        if (_closed)
            return;

        _saving = false;
        if (outcome.Error is { } error)
        {
            if (error == FavoriteError.Conflict)
            {
                _reloadRequired = true;
                _statusLabel.Text = FormatConflictReloadMessage(inRenameEditor: false);
            }
            else
            {
                _statusLabel.Text = FavoritesMessageFormatter.FormatError(error, outcome.Detail);
            }

            UpdateHelp();
            SetNeedsDraw();
            return;
        }

        var removedIndex = FavoriteListState.FindIndexByPath(_favorites, targetPath);
        if (removedIndex < 0)
            removedIndex = previousIndex;

        _favorites = [.. outcome.Favorites];
        _statusLabel.Text = "";

        var previousNameWidth = _nameColWidth;
        var previousDetailRows = _detailRows;
        ComputeColumnLayout();
        if (_nameColWidth != previousNameWidth || _detailRows != previousDetailRows)
        {
            ApplyDetailLayout();
            RebuildAllRows();
        }
        else if (removedIndex >= 0 && removedIndex < _rowTexts.Count)
        {
            _rowTexts.RemoveAt(removedIndex);
        }
        else
        {
            RebuildAllRows();
        }

        if (_favorites.Length == 0)
        {
            _list.SelectedItem = null;
        }
        else
        {
            var nextIndex = removedIndex < _favorites.Length ? removedIndex : _favorites.Length - 1;
            _list.SelectedItem = Math.Clamp(nextIndex, 0, _favorites.Length - 1);
            _list.EnsureSelectedItemVisible();
        }

        UpdateEmptyState();
        UpdateSelectionDetails();
        UpdateHelp();
        SetNeedsDraw();
    }

    private Favorite? GetSelectedFavorite() =>
        _list.SelectedItem is int index && index >= 0 && index < _favorites.Length
            ? _favorites[index]
            : null;

    private void ComputeColumnLayout()
    {
        var availableWidth = _list.Viewport.Width > 0 ? _list.Viewport.Width : Math.Max(8, Viewport.Width - 2);
        if (availableWidth <= 0)
            availableWidth = Math.Max(8, Frame.Width - 4);
        _listWidth = availableWidth;

        var maxName = 0;
        for (var i = 0; i < _favorites.Length; i++)
            maxName = Math.Max(maxName, TerminalText.MeasureColumns(_favorites[i].Name));

        if (_listWidth >= 16)
        {
            _gutterWidth = 2;
            var minName = Math.Min(8, Math.Max(4, _listWidth / 3));
            var maxNameAllowed = Math.Max(minName, (_listWidth - _gutterWidth) * 2 / 5);
            _nameColWidth = Math.Clamp(Math.Max(maxName, minName), minName, maxNameAllowed);
            _pathColWidth = Math.Max(1, _listWidth - _nameColWidth - _gutterWidth);
        }
        else
        {
            _gutterWidth = _listWidth >= 6 ? 1 : 0;
            _nameColWidth = Math.Max(1, (_listWidth - _gutterWidth) / 2);
            _pathColWidth = Math.Max(0, _listWidth - _nameColWidth - _gutterWidth);
        }

        var contentHeight = Viewport.Height > 0 ? Viewport.Height : Math.Max(1, Frame.Height - 2);
        _viewportHeight = contentHeight;
        _detailRows = ComputeDetailRows(GetSelectedFavorite(), contentHeight);
    }

    private int ComputeDetailRows(Favorite? selected, int contentHeight)
    {
        if (selected is null || contentHeight <= 4)
            return 0;

        if (TerminalText.MeasureColumns(selected.Path) <= _pathColWidth)
            return 0;

        var wrappedCount = TerminalText.Wrap(selected.Path, Math.Max(1, _listWidth)).Count;
        var maxDetailBudget = Math.Max(1, contentHeight - 3);
        return Math.Min(wrappedCount, maxDetailBudget);
    }

    private void ApplyDetailLayout()
    {
        var bottomReserve = 2 + _detailRows;
        var listTop = _detailRows > 0 && _viewportHeight > 0 && _detailRows > _viewportHeight - 4 ? 0 : 1;
        _list.Y = listTop;
        _list.Height = Dim.Fill(bottomReserve);
        _emptyLabel.Y = listTop;
        _emptyLabel.Height = Dim.Fill(bottomReserve);
        _detailList.Y = Pos.AnchorEnd(bottomReserve);
        _detailList.Height = _detailRows;
        _detailList.Visible = _detailRows > 0;
        SetNeedsLayout();
        Layout();
    }

    private void UpdateColumnLayoutAndRows(bool rebuildAll)
    {
        var oldWidth = _listWidth;
        var oldNameWidth = _nameColWidth;
        var oldDetailRows = _detailRows;

        ComputeColumnLayout();
        if (oldDetailRows != _detailRows)
            ApplyDetailLayout();

        if (rebuildAll || oldWidth != _listWidth || oldNameWidth != _nameColWidth)
            RebuildAllRows();
    }

    private void RebuildAllRows()
    {
        var selected = _list.SelectedItem;
        var rows = new string[_favorites.Length];
        for (var i = 0; i < _favorites.Length; i++)
            rows[i] = FormatRow(_favorites[i]);

        // Replace the source once instead of calling Add per item (which fires O(N^2) CollectionChanged work in ListView).
        _rowTexts = new ObservableCollection<string>(rows);
        _list.SetSource(_rowTexts);

        if (_favorites.Length > 0 && selected is int idx)
            _list.SelectedItem = Math.Clamp(idx, 0, _favorites.Length - 1);
    }

    private string FormatRow(Favorite favorite)
    {
        var clippedName = TerminalText.Clip(favorite.Name, _nameColWidth);
        var nameCols = TerminalText.MeasureColumns(clippedName);
        var pad = nameCols < _nameColWidth ? new string(' ', _nameColWidth - nameCols) : "";
        if (_pathColWidth <= 0)
            return clippedName + pad;

        var gutter = _gutterWidth > 0 ? new string(' ', _gutterWidth) : "";
        var clippedPath = TerminalText.Clip(favorite.Path, _pathColWidth, keepEnd: true);
        return $"{clippedName}{pad}{gutter}{clippedPath}";
    }

    private bool UpdateSelectionDetails()
    {
        var previousOverflow = _detailOverflow;
        if (GetSelectedFavorite() is not { } selected)
        {
            FullPathPreview = null;
            _detailPath = null;
            _detailOverflow = false;
            _detailList.CanFocus = false;
            _detailList.SelectedItem = null;
            _detailList.SetSource(new ObservableCollection<string>());
            if (_detailRows != 0)
            {
                _detailRows = 0;
                ApplyDetailLayout();
            }

            if (_detailList.HasFocus && !_isRenaming)
                _list.SetFocus();
            return _detailOverflow != previousOverflow;
        }

        var contentHeight = Viewport.Height > 0 ? Viewport.Height : Math.Max(1, Frame.Height - 2);
        var desiredDetailRows = ComputeDetailRows(selected, contentHeight);
        if (desiredDetailRows != _detailRows)
        {
            _detailRows = desiredDetailRows;
            ApplyDetailLayout();
            _list.EnsureSelectedItemVisible();
        }

        FullPathPreview = selected.Path;
        if (_detailRows <= 0)
        {
            _detailPath = null;
            _detailOverflow = false;
            _detailList.CanFocus = false;
            _detailList.SelectedItem = null;
            _detailList.SetSource(new ObservableCollection<string>());
            if (_detailList.HasFocus && !_isRenaming)
                _list.SetFocus();
            return _detailOverflow != previousOverflow;
        }

        var wrapWidth = Math.Max(1, _listWidth);
        if (!string.Equals(_detailPath, selected.Path, StringComparison.Ordinal) || wrapWidth != _detailWrapWidth)
        {
            var samePath = string.Equals(_detailPath, selected.Path, StringComparison.Ordinal);
            var wrapped = TerminalText.Wrap(selected.Path, wrapWidth);
            _detailPath = selected.Path;
            _detailWrapWidth = wrapWidth;
            _detailList.SetSource(new ObservableCollection<string>(wrapped));
            if (wrapped.Count > 0)
            {
                if (!samePath)
                {
                    _detailList.SelectedItem = 0;
                    _detailList.Viewport = _detailList.Viewport with { Y = 0 };
                }
                else
                {
                    _detailList.SelectedItem = Math.Clamp(_detailList.SelectedItem ?? 0, 0, wrapped.Count - 1);
                    _detailList.EnsureSelectedItemVisible();
                }
            }
            else
            {
                _detailList.SelectedItem = null;
            }
        }

        var lineCount = _detailList.Source?.Count ?? 0;
        _detailOverflow = lineCount > _detailRows;
        _detailList.CanFocus = _detailOverflow && !_isRenaming;
        if (!_detailOverflow && _detailList.HasFocus && !_isRenaming)
            _list.SetFocus();
        return _detailOverflow != previousOverflow;
    }

    private void UpdateEmptyState()
    {
        var wrapWidth = Math.Max(8, _listWidth);
        if (_loading)
        {
            _emptyLabel.Visible = true;
            _emptyLabel.Text = string.Join('\n', TerminalText.Wrap("Loading favorites…", wrapWidth));
            return;
        }

        if (_loadFailed)
        {
            var retryGesture = Settings.KeyBindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.OpenFavorite);
            var message = _loadErrorText ?? "Could not load favorites.";
            if (retryGesture is { } retry)
                message += $"\n\nPress {retry.Format()} to retry.";
            _emptyLabel.Visible = true;
            _emptyLabel.Text = string.Join('\n', TerminalText.Wrap(message, wrapWidth));
            return;
        }

        if (_favorites.Length == 0)
        {
            var message = "No favorite folders yet.";
            if (AvailableCommands.Contains(FileCommand.AddFavorite) &&
                Settings.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.AddFavorite) is { } addKey)
            {
                message += $"\nPress {addKey.Format()} in a pane to add the focused folder.";
            }

            _emptyLabel.Visible = true;
            _emptyLabel.Text = string.Join('\n', TerminalText.Wrap(message, wrapWidth));
            return;
        }

        _emptyLabel.Visible = false;
        _emptyLabel.Text = "";
    }

    private void UpdateHelp()
    {
        if (!Settings.ShowKeyHints)
        {
            _helpLabel.Text = "";
            return;
        }

        var bindings = Settings.KeyBindings;
        var parts = new List<string>(6);
        if (_isRenaming)
        {
            if (!_reloadRequired)
                AddHint(parts, bindings, InputContext.DialogTextField, KeyAction.DialogSubmit, "Save");
            AddHint(parts, bindings, InputContext.DialogTextField, KeyAction.DialogCancel, "Cancel");
            AddHint(parts, bindings, InputContext.DialogTextField, KeyAction.ShowKeybindings, "Help");
        }
        else if (_loadFailed || _reloadRequired)
        {
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.OpenFavorite, _loadFailed ? "Retry" : "Reload");
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.DialogCancel, "Close");
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.ShowKeybindings, "Help");
        }
        else if (ReferenceEquals(MostFocused, _detailList))
        {
            AddHint(parts, bindings, InputContext.DialogList, KeyAction.DialogNextControl, "List");
            AddHint(parts, bindings, InputContext.DialogList, KeyAction.DialogCancel, "Close");
            AddHint(parts, bindings, InputContext.DialogList, KeyAction.ShowKeybindings, "Help");
        }
        else if (_favorites.Length == 0)
        {
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.DialogCancel, "Close");
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.ShowKeybindings, "Help");
        }
        else
        {
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.OpenFavorite, "Open");
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.RenameFavorite, "Rename");
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.RemoveFavorite, "Remove");
            if (_detailOverflow)
                AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.DialogNextControl, "Scroll");
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.ShowFullPath, "Path");
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.DialogCancel, "Close");
            AddHint(parts, bindings, InputContext.FavoritesList, KeyAction.ShowKeybindings, "Help");
        }

        var maxWidth = Math.Max(1, _listWidth);
        var text = string.Join("   ", parts);
        if (TerminalText.MeasureColumns(text) > maxWidth)
            text = string.Join("  ", parts);
        _helpLabel.Text = TerminalText.Clip(text, maxWidth);
    }

    private static void AddHint(
        List<string> parts,
        CommandKeyBindings bindings,
        InputContext context,
        KeyAction action,
        string label)
    {
        if (bindings.GetPrimaryGesture(context, action) is { } gesture)
            parts.Add($"{gesture.Format()} {label}");
    }

    private void PositionRenameField(int index)
    {
        var visibleRow = Math.Clamp(index - _list.Viewport.Top, 0, Math.Max(0, _list.Viewport.Height - 1));
        _renameField.X = _list.Frame.X;
        _renameField.Y = _list.Frame.Y + visibleRow;
        _renameField.Width = Math.Max(1, _nameColWidth);
        _renameField.Height = 1;
        SetNeedsLayout();
        Layout();
    }

    private void RestoreListTop(int desiredTop)
    {
        var maxTop = Math.Max(0, _rowTexts.Count - Math.Max(1, _list.Viewport.Height));
        var clampedTop = Math.Clamp(desiredTop, 0, maxTop);
        if (_list.Viewport.Y != clampedTop)
            _list.Viewport = _list.Viewport with { Y = clampedTop };
    }

    private void HandleLayoutChanged()
    {
        var availableWidth = _list.Viewport.Width > 0 ? _list.Viewport.Width : Viewport.Width - 2;
        var contentHeight = Viewport.Height > 0 ? Viewport.Height : Math.Max(1, Frame.Height - 2);
        if (availableWidth <= 0)
            return;

        if (availableWidth == _listWidth && contentHeight == _viewportHeight && !_isRenaming)
            return;

        var oldNameWidth = _nameColWidth;
        var oldDetailRows = _detailRows;
        var oldListWidth = _listWidth;

        ComputeColumnLayout();
        if (oldDetailRows != _detailRows)
            ApplyDetailLayout();

        if (oldListWidth != _listWidth || oldNameWidth != _nameColWidth)
            RebuildAllRows();

        UpdateSelectionDetails();
        if (_isRenaming && _renameTargetIndex >= 0 && _renameTargetIndex < _favorites.Length)
        {
            _list.SelectedItem = _renameTargetIndex;
            _list.EnsureSelectedItemVisible();
            _renameSavedTop = _list.Viewport.Top;
            PositionRenameField(_renameTargetIndex);
        }
        else
        {
            UpdateEmptyState();
        }

        UpdateHelp();
        SetNeedsDraw();
    }

    private string FormatConflictReloadMessage(bool inRenameEditor)
    {
        var cancel = Settings.KeyBindings.GetPrimaryGesture(InputContext.DialogTextField, KeyAction.DialogCancel);
        var reload = Settings.KeyBindings.GetPrimaryGesture(InputContext.FavoritesList, KeyAction.OpenFavorite);
        if (inRenameEditor)
        {
            if (cancel is { } cancelKey && reload is { } reloadKey)
                return $"Changed externally. {cancelKey.Format()}, then {reloadKey.Format()} to reload.";
            if (cancel is { } cancelOnly)
                return $"Changed externally. {cancelOnly.Format()}, then reopen favorites.";
            return "Changed externally. Reopen favorites to reload.";
        }

        return reload is { } listReloadKey
            ? $"Favorites changed externally. Press {listReloadKey.Format()} to reload."
            : "Favorites changed externally. Reopen favorites to reload.";
    }

    private void SubscribeScreenChanged()
    {
        UnsubscribeScreenChanged();
        if (App is not { } app)
            return;

        _subscribedApp = app;
        app.ScreenChanged += HandleScreenChanged;
    }

    private void UnsubscribeScreenChanged()
    {
        if (_subscribedApp is null)
            return;

        _subscribedApp.ScreenChanged -= HandleScreenChanged;
        _subscribedApp = null;
    }

    private void HandleScreenChanged(object? sender, EventArgs<Rectangle> args) =>
        ApplyScreenSize(args.Value);

    private void ApplyScreenSize(Rectangle screen)
    {
        var (width, height) = ComputeDialogSize(screen);
        Width = width;
        Height = height;
        SetNeedsLayout();
        Layout();
        HandleLayoutChanged();
        SetNeedsDraw();
    }

    private void CloseDialog()
    {
        StopDialog();
        RequestClose();
    }

    private void StopDialog()
    {
        if (_closed)
            return;

        _closed = true;
        _loadCancellation.Cancel();
        _loadCancellation.Dispose();
        UnsubscribeScreenChanged();
        _navigation?.Dispose();
        _navigation = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            StopDialog();
        base.Dispose(disposing);
    }

    private static Label CreateLabel(Pos x, Pos y) => new()
    {
        HotKeySpecifier = new Rune(0xffff),
        X = x,
        Y = y,
        Width = Dim.Fill(1)
    };

    public static void Show(
        IApplication app,
        NavigationSession session,
        FavoritesRunner runner,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        var screen = app.Driver?.Screen ?? new Rectangle(0, 0, 80, 24);
        var (width, height) = ComputeDialogSize(screen);
        using var dialog = new FavoritesDialog(session, runner, settings, width, height, availableCommands);
        app.Run(dialog);
    }
}

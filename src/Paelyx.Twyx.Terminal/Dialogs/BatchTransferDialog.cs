using System.Collections.ObjectModel;
using System.Globalization;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class BatchTransferDialog : TwyxDialog
{
    private readonly BatchSelection _selection;
    private readonly Label _summaryLabel;
    private BatchOperationSnapshot? _snapshot;
    private BatchReviewPages? _pages;
    private readonly IFileOperations _operations;
    private readonly Action<Action> _post;
    private readonly TextField _input;
    private readonly Label _statusLabel;
    private readonly Label _sourceChangedLabel;
    private readonly ListView _reviewList;
    private readonly Button _confirmButton;
    private readonly Button _cancelButton;
    private readonly Button _prevPageButton;
    private readonly Button _nextPageButton;
    private int _totalPages = 1;

    private readonly SemaphoreSlim _validateSlot = new(1, 1);
    private CancellationTokenSource? _pendingValidation;
    private long _inputVersion;
    private bool _submitAfterValidation;
    private long _validatedVersion;
    private string? _validatedInput;
    private BatchTransferValidationResult? _validatedResult;
    private List<string> _fullItemTexts = [];
    private int _currentPage;
    private bool _closed;

    public BatchTransferPlan? ConfirmedPlan { get; private set; }

    internal bool CanConfirm =>
        !_closed && CanReviewPaths(_reviewList, _confirmButton) &&
        _validatedVersion == _inputVersion &&
        string.Equals(_validatedInput, _input.Text ?? "", StringComparison.Ordinal) &&
        _validatedResult is { IsValid: true, DestinationDirectory: not null };

    protected override bool AllowListCloseConfirm => false;

    internal BatchTransferDialog(
        BatchSelection selection,
        IFileOperations operations,
        Action<Action> post,
        TerminalSettings settings,
        int width,
        int height,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base(selection.Kind == FileOperationKind.Copy ? "Copy" : "Move", width, height, settings, availableCommands)
    {
        _selection = selection;
        _operations = operations;
        _post = post;

        var compact = height < 17;
        var row = compact ? 0 : 1;
        _summaryLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = row++,
            Width = Dim.Fill(1),
            Text = string.Create(CultureInfo.InvariantCulture, $"{selection.TotalMarkCount} marked")
        };
        Add(_summaryLabel);

        if (selection.HasDirectoryTargets)
        {
            var dirWarning = new Label
            {
                HotKeySpecifier = new System.Text.Rune(0xffff),
                X = 1,
                Y = row++,
                Width = Dim.Fill(1),
                Text = "Folders include all contents."
            };
            Add(dirWarning);
        }

        if (selection.HasHiddenMarks)
        {
            var hiddenWarning = new Label
            {
                HotKeySpecifier = new System.Text.Rune(0xffff),
                X = 1,
                Y = row++,
                Width = Dim.Fill(1),
                Text = TerminalText.Clip(
                    string.Create(CultureInfo.InvariantCulture, $"Warning: {selection.HiddenMarkCount} hidden mark(s) included. Confirm explicitly below."),
                    InnerWidth)
            };
            Add(hiddenWarning);
        }

        if (!compact)
            row++;
        _input = new TextField { Text = TerminalText.EditableOrEmpty(selection.BaseDestinationDirectory ?? "") };
        ConfigureTextField(_input);
        AddField("To:", row, _input);
        row += compact ? 1 : 2;

        _statusLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = row++,
            Width = Dim.Fill(1),
            Text = "Checking destination and targets…"
        };
        Add(_statusLabel);

        // Terminal.Gui includes a bottom margin in each page button frame.
        _sourceChangedLabel = new Label
        {
            X = 1,
            Y = row + 1,
            Width = Dim.Fill(1),
            Text = "Source changed. Close and retry.",
            Visible = false
        };
        Add(_sourceChangedLabel);

        _reviewList = CreateScrollableList(["Checking…"]);
        _reviewList.X = 1;
        _reviewList.Y = row + 1;
        _reviewList.Width = Dim.Fill(1);
        _reviewList.Height = Dim.Fill();
        _reviewList.ValueChanged += (_, _) => UpdateFullPathPreview();
        Add(_reviewList);

        var verb = selection.Kind == FileOperationKind.Copy ? "Copy" : "Move";
        var confirmText = selection.HasHiddenMarks
            ? string.Create(CultureInfo.InvariantCulture, $"{verb} incl. {selection.HiddenMarkCount} hidden")
            : verb;

        const string cancelLabel = "Cancel";
        var maxConfirmLength = width - 3 - 12 - cancelLabel.Length;
        if (selection.HasHiddenMarks && confirmText.Length > maxConfirmLength)
        {
            confirmText = string.Create(CultureInfo.InvariantCulture, $"{verb} ({selection.HiddenMarkCount} hidden)");
            if (confirmText.Length > maxConfirmLength)
                confirmText = verb;
        }

        _confirmButton = new Button { Text = confirmText };
        _cancelButton = new Button { Text = cancelLabel };

        _confirmButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            TryConfirm();
        };
        _cancelButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            CloseWithoutResult();
        };

        AddActionButton(_confirmButton, selection.HasHiddenMarks ? null : _input);
        AddActionButton(_cancelButton);

        _prevPageButton = new Button { Text = "Prev", Visible = false };
        _nextPageButton = new Button { Text = "Next", Visible = false };
        _prevPageButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            ChangePage(-1);
        };
        _nextPageButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            ChangePage(1);
        };
        AddPageButtons(_prevPageButton, _nextPageButton, row - 1);

        _input.TextChanged += (_, _) => ScheduleValidate();
        _input.HasFocusChanged += (_, _) => _submitAfterValidation = false;

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
            {
                StopValidating();
                return;
            }

            if (selection.HasHiddenMarks)
            {
                _cancelButton.SetFocus();
            }
            else
            {
                _input.SetFocus();
                var graphemes = GraphemeHelper.GetGraphemes(_input.Text).Count();
                _input.SelectedStart = -1;
                _input.InsertionPoint = graphemes;
            }

            if (_input.Text.Length == 0 && selection.BaseDestinationDirectory is { Length: > 0 })
            {
                _statusLabel.Text = UneditableDestination;
                SetReviewLines([], []);
                return;
            }
            ScheduleValidate();
        };
    }

    protected override bool OnFieldSubmitRequested()
    {
        if (_selection.HasHiddenMarks)
        {
            if (CanConfirm)
                _cancelButton.SetFocus();
            return true;
        }

        if (_validatedVersion != _inputVersion)
            _submitAfterValidation = true;
        else
            TryConfirm();

        return true;
    }

    protected override void OnCancelRequested() => CloseWithoutResult();

    private void CloseWithoutResult()
    {
        StopValidating();
        ConfirmedPlan = null;
        RequestClose();
    }

    private void CancelValidation()
    {
        _pendingValidation?.Cancel();
        _pendingValidation?.Dispose();
        _pendingValidation = null;
    }

    private void StopValidating()
    {
        _closed = true;
        CancelValidation();
    }

    private void ScheduleValidate()
    {
        if (_closed)
            return;

        CancelValidation();
        _submitAfterValidation = false;
        var version = ++_inputVersion;
        var inputText = _input.Text ?? "";
        _validatedResult = null;
        _prevPageButton.Visible = _nextPageButton.Visible = false;
        _statusLabel.Width = Dim.Fill(1);
        _statusLabel.Text = "Checking destination and targets…";
        SetReviewLines(["Checking…"], ["Checking…"]);

        _pendingValidation = new CancellationTokenSource();
        _ = ValidateAsync(version, inputText, _pendingValidation.Token);
    }

    private async Task ValidateAsync(long version, string inputText, CancellationToken token)
    {
        try
        {
            await Task.Delay(75, token).ConfigureAwait(false);
            await _validateSlot.WaitAsync(token).ConfigureAwait(false);
            BatchTransferValidationResult result;
            try
            {
                // Only one validation runs at a time. Reuse completed preparation across destination edits.
                _snapshot ??= _selection.Prepare(token);
                _pages ??= new BatchReviewPages(_snapshot, Settings.KeyBindings);
                result = BatchTransferValidator.Validate(_snapshot, inputText, _operations, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
            {
                result = new BatchTransferValidationResult(
                    IsValid: false,
                    DestinationDirectory: null,
                    Targets: [],
                    Issues: [new BatchValidationIssue(BatchConflictKind.InvalidDestination, FileOperationErrorCode.IoError, inputText)]);
            }
            finally
            {
                _validateSlot.Release();
            }

            if (!token.IsCancellationRequested)
            {
                _post(() =>
                {
                    if (!_closed && version == _inputVersion)
                        ApplyValidationResult(version, inputText, result);
                });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Superseded by newer input or dialog close.
        }
    }

    private void ApplyValidationResult(long version, string inputText, BatchTransferValidationResult result)
    {
        if (_snapshot is { } snapshot)
        {
            Title = BuildTitle(snapshot);
            _summaryLabel.Text = TerminalText.Clip(BuildSummaryLine(snapshot), InnerWidth);
        }

        _validatedVersion = version;
        _validatedInput = inputText;
        _validatedResult = result;
        _currentPage = 0;
        if (result.InvalidatedMarkIds is { Count: > 0 })
        {
            _input.ReadOnly = true;
            _sourceChangedLabel.Visible = true;
            _reviewList.Y = Pos.Bottom(_sourceChangedLabel);
        }

        RenderCurrentValidationPage();
        SetNeedsDraw();
        if (_submitAfterValidation && _input.HasFocus && !IsNestedModalOpen)
            TryConfirm();
    }

    private void ChangePage(int delta)
    {
        var next = Math.Clamp(_currentPage + delta, 0, _totalPages - 1);
        if (next == _currentPage)
            return;

        _currentPage = next;
        RenderCurrentValidationPage();
        SetNeedsDraw();
    }

    private void RenderCurrentValidationPage()
    {
        if (_validatedResult is not { } result || _pages is null)
            return;

        _totalPages = _pages.Count(result);
        _prevPageButton.Visible = _nextPageButton.Visible = _totalPages > 1;
        var status = result.IsValid
            ? $"Ready: {result.DestinationDirectory}"
            : string.Create(CultureInfo.InvariantCulture, $"Blocked: {result.Issues.Count} conflict(s). Resolve before continuing.");
        var reserved = _totalPages > 1 ? 22 : 1;
        var available = InnerWidth - reserved + 1;
        if (_totalPages > 1)
        {
            var page = string.Create(CultureInfo.InvariantCulture, $"{_currentPage + 1}/{_totalPages}");
            var fullStatus = $"Page {page} · {status}";
            status = !result.IsValid && fullStatus.Length > available
                ? $"Blocked {page}"
                : fullStatus;
        }

        _statusLabel.Width = Dim.Fill(reserved);
        _statusLabel.Text = TerminalText.Clip(status, available);
        var (lines, paths) = _pages.Render(_currentPage, Math.Max(10, InnerWidth - 1), result);
        SetReviewLines(lines, paths);
    }

    private void SetReviewLines(List<string> displayLines, List<string> fullLines)
    {
        _fullItemTexts = fullLines;
        _reviewList.SetSource(new ObservableCollection<string>(displayLines));
        if (displayLines.Count > 0)
            _reviewList.SelectedItem = 0;
        UpdateFullPathPreview();
    }

    private void UpdateFullPathPreview()
    {
        if (_reviewList.SelectedItem is int idx && idx >= 0 && idx < _fullItemTexts.Count)
            FullPathPreview = _fullItemTexts[idx];
        else
            FullPathPreview = _validatedResult?.DestinationDirectory;
    }

    private void TryConfirm()
    {
        if (!CanReviewPaths(_reviewList, _confirmButton))
        {
            _statusLabel.Text = "Enlarge window to review paths.";
            return;
        }

        if (!CanConfirm || _snapshot is null || _validatedResult is not { IsValid: true, DestinationDirectory: not null } confirmed)
            return;

        StopValidating();
        ConfirmedPlan = new BatchTransferPlan(_snapshot, confirmed.Targets);
        RequestClose();
    }

    private static string BuildTitle(BatchOperationSnapshot snapshot)
    {
        var verb = snapshot.Kind == FileOperationKind.Copy ? "Copy" : "Move";
        var noun = snapshot.EffectiveTargetCount == 1 ? "target" : "targets";
        return string.Create(CultureInfo.InvariantCulture, $"{verb} {snapshot.EffectiveTargetCount} {noun}");
    }

    private static string BuildSummaryLine(BatchOperationSnapshot snapshot)
    {
        var parts = new List<string>(4)
        {
            string.Create(CultureInfo.InvariantCulture, $"{snapshot.TotalMarkCount} marked"),
            string.Create(CultureInfo.InvariantCulture, $"{snapshot.EffectiveTargetCount} effective")
        };
        if (snapshot.HiddenMarkCount > 0)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{snapshot.HiddenMarkCount} hidden"));
        if (snapshot.CoveredDescendantCount > 0)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{snapshot.CoveredDescendantCount} inside marked folders"));
        return string.Join(" · ", parts);
    }

    public static BatchTransferPlan? Show(
        IApplication app,
        Action<BatchOperationSnapshot, IReadOnlySet<long>> reconcileInvalidated,
        BatchSelection selection,
        IFileOperations operations,
        Action<Action> post,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        var width = ComputeWidth(app, preferredMax: 92, minWidth: 40);
        var screenHeight = app.Driver?.Screen.Height ?? 24;
        if (screenHeight < 14 || app.Driver?.Screen.Width < 40)
        {
            MessageDialog.Show(app, "Review unavailable", "Enlarge the terminal to review all paths.", settings, availableCommands);
            return null;
        }
        var height = Math.Clamp(screenHeight - 2, 14, 22);

        using var dialog = new BatchTransferDialog(
            selection,
            operations,
            post,
            settings,
            width,
            height,
            availableCommands);
        app.Run(dialog);
        if (dialog._snapshot is { } snapshot && dialog._validatedResult?.InvalidatedMarkIds is { Count: > 0 } ids)
            reconcileInvalidated(snapshot, ids);
        return dialog.ConfirmedPlan;
    }
}

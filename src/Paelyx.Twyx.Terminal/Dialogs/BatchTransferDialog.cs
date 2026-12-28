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
    private readonly BatchReviewPages _pages;

    private readonly BatchOperationSnapshot _snapshot;
    private readonly IFileOperations _operations;
    private readonly Action<Action> _post;
    private readonly TextField _input;
    private readonly Label _statusLabel;
    private readonly ListView _reviewList;
    private readonly Button _confirmButton;
    private readonly Button _cancelButton;
    private readonly Button _prevPageButton;
    private readonly Button _nextPageButton;
    private int _totalPages = 1;

    private readonly SemaphoreSlim _validateSlot = new(1, 1);
    private CancellationTokenSource? _pendingValidation;
    private long _inputVersion;
    private long _validatedVersion;
    private string? _validatedInput;
    private BatchTransferValidationResult? _validatedResult;
    private List<string> _fullItemTexts = [];
    private int _currentPage;
    private bool _closed;

    public BatchTransferPlan? ConfirmedPlan { get; private set; }

    internal bool CanConfirm =>
        !_closed &&
        _validatedVersion == _inputVersion &&
        string.Equals(_validatedInput, _input.Text ?? "", StringComparison.Ordinal) &&
        _validatedResult is { IsValid: true, DestinationDirectory: not null };

    protected override bool AllowListCloseConfirm => false;

    internal BatchTransferDialog(
        BatchOperationSnapshot snapshot,
        IFileOperations operations,
        Action<Action> post,
        TerminalSettings settings,
        int width,
        int height,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base(BuildTitle(snapshot), width, height, settings, availableCommands)
    {
        _snapshot = snapshot;
        _operations = operations;
        _post = post;
        _pages = new BatchReviewPages(snapshot, settings.KeyBindings);

        var row = 1;
        var summaryLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = row++,
            Width = Dim.Fill(1),
            Text = TerminalText.Clip(BuildSummaryLine(snapshot), InnerWidth)
        };
        Add(summaryLabel);

        if (snapshot.HasDirectoryTargets)
        {
            var dirWarning = new Label
            {
                HotKeySpecifier = new System.Text.Rune(0xffff),
                X = 1,
                Y = row++,
                Width = Dim.Fill(1),
                Text = TerminalText.Clip("Note: Folders are processed with all contents, including filtered or hidden items.", InnerWidth)
            };
            Add(dirWarning);
        }

        if (snapshot.HasHiddenMarks)
        {
            var hiddenWarning = new Label
            {
                HotKeySpecifier = new System.Text.Rune(0xffff),
                X = 1,
                Y = row++,
                Width = Dim.Fill(1),
                Text = TerminalText.Clip(
                    string.Create(CultureInfo.InvariantCulture, $"Warning: {snapshot.HiddenMarkCount} hidden mark(s) included. Confirm explicitly below."),
                    InnerWidth)
            };
            Add(hiddenWarning);
        }

        row++;
        _input = new TextField { Text = snapshot.BaseDestinationDirectory ?? "" };
        ConfigureTextField(_input);
        AddField("To:", row, _input);
        row += 2;

        _statusLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = row++,
            Width = Dim.Fill(1),
            Text = "Checking destination and targets…"
        };
        Add(_statusLabel);

        _reviewList = CreateScrollableList(["Checking…"]);
        _reviewList.X = 1;
        _reviewList.Y = row;
        _reviewList.Width = Dim.Fill(1);
        _reviewList.Height = Dim.Fill();
        _reviewList.ValueChanged += (_, _) => UpdateFullPathPreview();
        Add(_reviewList);

        var verb = snapshot.Kind == FileOperationKind.Copy ? "Copy" : "Move";
        var confirmText = snapshot.HasHiddenMarks
            ? string.Create(CultureInfo.InvariantCulture, $"{verb} incl. {snapshot.HiddenMarkCount} hidden")
            : verb;

        _confirmButton = new Button { Text = confirmText };
        _cancelButton = new Button { Text = "Cancel" };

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

        AddActionButton(_confirmButton);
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
        AddActionButton(_prevPageButton);
        AddActionButton(_nextPageButton);

        _input.TextChanged += (_, _) => ScheduleValidate();

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
            {
                StopValidating();
                return;
            }

            if (snapshot.HasHiddenMarks)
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

            ScheduleValidate();
        };
    }

    // Pressing Enter in the destination field never executes a batch operation; move focus to review or Cancel.
    protected override bool OnFieldSubmitRequested()
    {
        if (CanConfirm)
        {
            if (_snapshot.HasHiddenMarks)
                _cancelButton.SetFocus();
            else
                _reviewList.SetFocus();
        }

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
        var version = ++_inputVersion;
        var inputText = _input.Text ?? "";
        _validatedResult = null;
        _prevPageButton.Visible = _nextPageButton.Visible = false;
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
        _validatedVersion = version;
        _validatedInput = inputText;
        _validatedResult = result;
        _currentPage = 0;
        if (result.InvalidatedMarkIds is { Count: > 0 })
            _input.ReadOnly = true;

        RenderCurrentValidationPage();
        SetNeedsDraw();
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
        if (_validatedResult is not { } result)
            return;

        _totalPages = _pages.Count(result);
        _prevPageButton.Visible = _nextPageButton.Visible = _totalPages > 1;
        var page = _totalPages > 1
            ? string.Create(CultureInfo.InvariantCulture, $"Page {_currentPage + 1}/{_totalPages} · ")
            : "";
        var status = result.IsValid
            ? $"Ready: {result.DestinationDirectory}"
            : result.InvalidatedMarkIds is { Count: > 0 }
                ? "Source changed. Close and review remaining marks."
                : string.Create(CultureInfo.InvariantCulture, $"Blocked: {result.Issues.Count} conflict(s). Resolve before continuing.");
        _statusLabel.Text = TerminalText.Clip(page + status, InnerWidth);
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
        if (!CanConfirm || _validatedResult is not { IsValid: true, DestinationDirectory: not null } confirmed)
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
        Action<IReadOnlySet<long>> reconcileInvalidated,
        BatchOperationSnapshot snapshot,
        IFileOperations operations,
        Action<Action> post,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        var width = ComputeWidth(app, preferredMax: 92, minWidth: 40);
        var screenHeight = app.Driver?.Screen.Height ?? 24;
        var height = Math.Clamp(Math.Min(22, screenHeight - 2), 14, Math.Max(14, screenHeight - 2));

        using var dialog = new BatchTransferDialog(
            snapshot,
            operations,
            post,
            settings,
            width,
            height,
            availableCommands);
        app.Run(dialog);
        if (dialog._validatedResult?.InvalidatedMarkIds is { Count: > 0 } ids)
            reconcileInvalidated(ids);
        return dialog.ConfirmedPlan;
    }
}

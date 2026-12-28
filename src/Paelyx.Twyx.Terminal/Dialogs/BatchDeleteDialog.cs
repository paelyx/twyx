using System.Collections.ObjectModel;
using System.Globalization;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class BatchDeleteDialog : TwyxDialog
{
    private readonly BatchReviewPages _pages;

    private readonly ListView _reviewList;
    private readonly Label _pageLabel;
    private readonly Button _confirmButton;
    private readonly Button _cancelButton;
    private readonly int _totalPages;
    private List<string> _fullItemTexts = [];
    private int _currentPage;

    public bool Confirmed { get; private set; }

    protected override bool AllowListCloseConfirm => false;

    internal BatchDeleteDialog(
        BatchDeletionPlan plan,
        TerminalSettings settings,
        int width,
        int height,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base(BuildTitle(plan.Snapshot), width, height, settings, availableCommands)
    {
        var snapshot = plan.Snapshot;
        var isRecycle = snapshot.Kind == FileOperationKind.Recycle;
        _pages = new BatchReviewPages(snapshot, settings.KeyBindings);
        _totalPages = _pages.Count();

        var row = height < 16 ? 0 : 1;
        var summary = BuildSummaryLine(snapshot);
        Add(new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = row++,
            Width = Dim.Fill(1),
            Text = TerminalText.Clip(summary, InnerWidth)
        });

        var actionNotice = isRecycle
            ? "Move these items to Recycle Bin?"
            : "Permanent deletion. No undo.";
        Add(new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = row++,
            Width = Dim.Fill(1),
            Text = TerminalText.Clip(actionNotice, InnerWidth)
        });

        if (snapshot.HasDirectoryTargets)
        {
            Add(new Label
            {
                HotKeySpecifier = new System.Text.Rune(0xffff),
                X = 1,
                Y = row++,
                Width = Dim.Fill(1),
                Text = "Folders include all contents."
            });
        }

        if (snapshot.HasHiddenMarks)
        {
            Add(new Label
            {
                HotKeySpecifier = new System.Text.Rune(0xffff),
                X = 1,
                Y = row++,
                Width = Dim.Fill(1),
                Text = snapshot.HiddenMarkCount == 1
                    ? "Warning: 1 hidden mark."
                    : string.Create(CultureInfo.InvariantCulture, $"Warning: {snapshot.HiddenMarkCount} hidden marks.")
            });
        }

        _pageLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = row++,
            Width = Dim.Fill(1),
            Text = ""
        };
        Add(_pageLabel);

        _reviewList = CreateScrollableList([]);
        _reviewList.X = 1;
        _reviewList.Y = _totalPages > 1 ? row + 1 : row;
        _reviewList.Width = Dim.Fill(1);
        _reviewList.Height = Dim.Fill();
        _reviewList.ValueChanged += (_, _) => UpdateFullPathPreview();
        Add(_reviewList);

        var confirmLabel = isRecycle
            ? snapshot.HasHiddenMarks
                ? string.Create(CultureInfo.InvariantCulture, $"Recycle incl. {snapshot.HiddenMarkCount} hidden")
                : "Move to Recycle Bin"
            : snapshot.HasHiddenMarks
                ? string.Create(CultureInfo.InvariantCulture, $"Delete permanently (incl. {snapshot.HiddenMarkCount} hidden)")
                : "Delete permanently";

        // Reserve the dialog frame, both button decorations, spacing and the Cancel caption.
        const string cancelLabel = "Cancel";
        var maxConfirmLength = width - 3 - 12 - cancelLabel.Length;
        if (snapshot.HasHiddenMarks && confirmLabel.Length > maxConfirmLength)
        {
            var verb = isRecycle ? "Recycle" : "Erase";
            confirmLabel = string.Create(CultureInfo.InvariantCulture, $"{verb} ({snapshot.HiddenMarkCount} hidden)");
            if (confirmLabel.Length > maxConfirmLength)
                confirmLabel = isRecycle ? "Recycle" : "Delete permanently";
        }

        _confirmButton = new Button { Text = confirmLabel };
        _cancelButton = new Button { Text = cancelLabel };

        _confirmButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            if (!CanReviewPaths(_reviewList, _confirmButton))
            {
                _pageLabel.Text = "Enlarge window";
                return;
            }

            Confirmed = true;
            RequestClose();
        };
        _cancelButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            Confirmed = false;
            RequestClose();
        };

        AddActionButton(_confirmButton);
        AddActionButton(_cancelButton);

        if (_totalPages > 1)
        {
            var prev = new Button { Text = "Prev" };
            var next = new Button { Text = "Next" };
            prev.Accepting += (_, args) =>
            {
                args.Handled = true;
                ChangePage(-1);
            };
            next.Accepting += (_, args) =>
            {
                args.Handled = true;
                ChangePage(1);
            };
            _pageLabel.Width = Dim.Fill(22);
            AddPageButtons(prev, next, row - 1);
        }

        RenderPage();

        IsRunningChanged += (_, args) =>
        {
            if (args.Value)
                _cancelButton.SetFocus();
        };
    }

    protected override void OnCancelRequested()
    {
        Confirmed = false;
        RequestClose();
    }

    private void ChangePage(int delta)
    {
        var next = Math.Clamp(_currentPage + delta, 0, _totalPages - 1);
        if (next == _currentPage)
            return;

        _currentPage = next;
        RenderPage();
        SetNeedsDraw();
    }

    private void RenderPage()
    {
        _pageLabel.Text = _totalPages > 1
            ? string.Create(CultureInfo.InvariantCulture, $"Page {_currentPage + 1}/{_totalPages}")
            : "Targets:";

        var (displayLines, fullLines) = _pages.Render(_currentPage, Math.Max(10, InnerWidth - 1));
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
            FullPathPreview = null;
    }

    private static string BuildTitle(BatchOperationSnapshot snapshot)
    {
        var action = snapshot.Kind == FileOperationKind.Recycle ? "Move to Recycle Bin?" : "Delete permanently?";
        return action;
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

    public static bool Show(
        IApplication app,
        BatchDeletionPlan plan,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        var width = ComputeWidth(app, preferredMax: 92, minWidth: 40);
        var screenHeight = app.Driver?.Screen.Height ?? 24;
        if (screenHeight < 14 || app.Driver?.Screen.Width < 40)
        {
            MessageDialog.Show(app, "Review unavailable", "Enlarge the terminal to review all paths.", settings, availableCommands);
            return false;
        }
        var height = Math.Clamp(screenHeight - 2, 14, 22);

        using var dialog = new BatchDeleteDialog(plan, settings, width, height, availableCommands);
        app.Run(dialog);
        return dialog.Confirmed;
    }
}

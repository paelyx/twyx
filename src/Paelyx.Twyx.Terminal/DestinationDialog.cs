using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class DestinationDialog : TwyxDialog
{
    private readonly string _sourcePath;
    private readonly string _baseDirectory;
    private readonly Func<string, PathProbeKind> _probe;
    private readonly Action<Action> _post;
    private readonly int _innerWidth;
    private readonly TextField _input;
    private readonly Label _previewLabel;
    private readonly Label _errorLabel;

    private readonly SemaphoreSlim _probeSlot = new(1, 1);
    private CancellationTokenSource? _pendingProbe;
    private long _inputVersion;
    private long _validatedVersion;
    private long? _pendingSubmitVersion;
    private string? _validatedInputText;
    private DestinationResolution? _validatedResolution;
    private bool _closed;

    public string? ResolvedDestination { get; private set; }

    internal DestinationDialog(
        string title,
        string actionLabel,
        string sourcePath,
        string baseDirectory,
        Func<string, PathProbeKind> probe,
        Action<Action> post,
        int width = 72)
        : base(title, width, 12)
    {
        _sourcePath = sourcePath;
        _baseDirectory = baseDirectory;
        _probe = probe;
        _post = post;
        _innerWidth = Math.Max(16, width - 6);

        var sourceName = Path.GetFileName(Path.TrimEndingDirectorySeparator(sourcePath));
        var defaultDest = Path.Combine(PathComparison.Normalize(baseDirectory), sourceName);

        var sourceLabel = new Label
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Text = "From: " + TerminalText.Clip(sourcePath, Math.Max(10, _innerWidth - 6), keepEnd: true)
        };

        var destCaption = new Label
        {
            X = 1,
            Y = 3,
            Text = "To:"
        };

        _input = new TextField
        {
            X = 5,
            Y = 3,
            Width = Dim.Fill(1),
            Text = defaultDest
        };

        _previewLabel = new Label
        {
            X = 1,
            Y = 5,
            Width = Dim.Fill(1),
            Text = ""
        };

        _errorLabel = new Label
        {
            X = 1,
            Y = 7,
            Width = Dim.Fill(1),
            Text = ""
        };

        var confirmButton = new Button { Text = actionLabel, IsDefault = true };
        var cancelButton = new Button { Text = "Cancel" };

        confirmButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            TrySubmit();
        };

        cancelButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            CloseWithoutResult();
        };

        _input.TextChanged += (_, _) => ScheduleResolve();
        _input.KeyDown += (_, key) =>
        {
            if (key.KeyCode == KeyCode.Enter && !key.IsCtrl && !key.IsAlt && !key.IsShift)
            {
                key.Handled = true;
                TrySubmit();
            }
        };

        Add(sourceLabel, destCaption, _input, _previewLabel, _errorLabel);
        AddButton(confirmButton);
        AddButton(cancelButton);

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
            {
                StopResolving();
                return;
            }

            _input.SetFocus();
            var graphemes = GraphemeHelper.GetGraphemes(_input.Text).Count();
            _input.SelectedStart = -1;
            _input.InsertionPoint = graphemes;
            ScheduleResolve();
        };
    }

    internal TextField InputField => _input;
    internal string PreviewText => _previewLabel.Text;
    internal string ErrorText => _errorLabel.Text;
    internal bool IsResolving => _validatedVersion != _inputVersion;

    protected override void OnCancelRequested() => CloseWithoutResult();

    private void CloseWithoutResult()
    {
        StopResolving();
        ResolvedDestination = null;
        App?.RequestStop();
    }

    private void CancelProbe()
    {
        _pendingProbe?.Cancel();
        _pendingProbe?.Dispose();
        _pendingProbe = null;
    }

    private void StopResolving()
    {
        _closed = true;
        CancelProbe();
    }

    private void ScheduleResolve()
    {
        if (_closed)
            return;

        CancelProbe();
        var version = ++_inputVersion;
        _pendingSubmitVersion = null;
        var inputText = _input.Text ?? "";
        if (string.IsNullOrWhiteSpace(inputText))
        {
            ApplyResolution(version, inputText, new(false, null, FileOperationErrorCode.InvalidPath));
            return;
        }

        _previewLabel.Text = "Checking…";
        _errorLabel.Text = "";
        _pendingProbe = new CancellationTokenSource();
        _ = ResolveAsync(version, inputText, _pendingProbe.Token);
    }

    private async Task ResolveAsync(long version, string inputText, CancellationToken token)
    {
        try
        {
            await Task.Delay(75, token).ConfigureAwait(false);
            await _probeSlot.WaitAsync(token).ConfigureAwait(false);
            DestinationResolution resolution;
            try
            {
                resolution = DestinationPathResolver.Resolve(_sourcePath, _baseDirectory, inputText, _probe, token);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
            {
                resolution = new(false, null, FileOperationErrorCode.IoError);
            }
            finally
            {
                _probeSlot.Release();
            }

            if (!token.IsCancellationRequested)
                _post(() =>
                {
                    if (!_closed && version == _inputVersion)
                        ApplyResolution(version, inputText, resolution);
                });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer edit or closing the dialog invalidated this preview.
        }
    }

    private void ApplyResolution(long version, string inputText, DestinationResolution resolution)
    {
        _validatedVersion = version;
        _validatedInputText = inputText;
        _validatedResolution = resolution;

        _previewLabel.Text = resolution.ResolvedPath is not null
            ? "Target: " + TerminalText.Clip(resolution.ResolvedPath, Math.Max(10, _innerWidth - 8), keepEnd: true)
            : "";

        _errorLabel.Text = resolution.IsValid
            ? ""
            : TerminalText.Clip(FormatDestinationError(resolution), _innerWidth);

        SetNeedsDraw();

        if (_pendingSubmitVersion != version)
            return;

        _pendingSubmitVersion = null;
        if (!resolution.IsValid || resolution.ResolvedPath is null)
        {
            _input.SetFocus();
            return;
        }

        if (resolution.AppendedSourceName)
        {
            _errorLabel.Text = TerminalText.Clip("Target is inside a folder. Press Enter again to confirm.", _innerWidth);
            _input.SetFocus();
            SetNeedsDraw();
            return;
        }

        StopResolving();
        ResolvedDestination = resolution.ResolvedPath;
        App?.RequestStop();
    }

    private void TrySubmit()
    {
        var currentText = _input.Text ?? "";

        // If the latest background probe is still running, queue submission for when it arrives (never block UI!).
        if (_validatedVersion != _inputVersion || !string.Equals(_validatedInputText, currentText, StringComparison.Ordinal))
        {
            _pendingSubmitVersion = _inputVersion;
            return;
        }

        if (_validatedResolution is not { IsValid: true, ResolvedPath: not null } confirmed)
        {
            _input.SetFocus();
            return;
        }

        // Confirm the EXACT previewed path without silently re-interpreting it on Enter.
        StopResolving();
        ResolvedDestination = confirmed.ResolvedPath;
        App?.RequestStop();
    }

    private static string FormatDestinationError(DestinationResolution resolution) => resolution.ErrorCode switch
    {
        FileOperationErrorCode.NameAlreadyExists => "Name already exists",
        FileOperationErrorCode.SameObject => "Source and destination are the same path.",
        FileOperationErrorCode.DestinationInsideSource => "Cannot place a folder inside itself.",
        FileOperationErrorCode.ParentNotFound => "Destination folder does not exist.",
        FileOperationErrorCode.IoError => "Could not check the destination path.",
        _ => "Invalid destination path."
    };

    public static string? Show(
        IApplication app,
        string title,
        string actionLabel,
        string sourcePath,
        string baseDirectory,
        Func<string, PathProbeKind> probe,
        Action<Action> post)
    {
        var screen = app.Driver?.Screen ?? new System.Drawing.Rectangle(0, 0, 80, 24);
        var width = Math.Clamp(Math.Min(76, screen.Width - 4), 32, Math.Max(32, screen.Width));

        using var dialog = new DestinationDialog(title, actionLabel, sourcePath, baseDirectory, probe, post, width);
        app.Run(dialog);
        return dialog.ResolvedDestination;
    }
}

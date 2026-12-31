using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class DestinationDialog : TwyxDialog
{
    private readonly string _sourcePath;
    private readonly string _baseDirectory;
    private readonly Func<string, PathProbeKind> _probe;
    private readonly Action<Action> _post;
    private readonly int _previewWidth;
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
        TerminalSettings settings,
        int width = 72,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base(title, width, 14, settings, availableCommands)
    {
        _sourcePath = sourcePath;
        _baseDirectory = baseDirectory;
        _probe = probe;
        _post = post;

        var sourceName = PathComparison.GetEntryName(sourcePath);
        var defaultDest = Path.Combine(PathComparison.Normalize(baseDirectory), sourceName);

        var sourceLabel = new Label { HotKeySpecifier = new System.Text.Rune(0xffff) };
        var sourceWidth = AddField("From:", 1, sourceLabel);
        sourceLabel.Text = TerminalText.Clip(sourcePath, sourceWidth, keepEnd: true);

        _input = new TextField { Text = TerminalText.EditableOrEmpty(defaultDest) };
        ConfigureTextField(_input);
        AddField("To:", 3, _input);

        _previewLabel = new Label { HotKeySpecifier = new System.Text.Rune(0xffff) };
        _previewWidth = AddField("Destination:", 5, _previewLabel);

        _errorLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = 7,
            Width = Dim.Fill(1),
            Text = ""
        };

        var confirmButton = new Button { Text = actionLabel };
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

        Add(_errorLabel);
        AddActionButton(confirmButton, _input);
        AddActionButton(cancelButton);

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
            if (_input.Text.Length == 0 && defaultDest.Length > 0)
            {
                _validatedInputText = "";
                _errorLabel.Text = UneditableDestination;
                return;
            }
            ScheduleResolve();
        };
    }

    internal TextField InputField => _input;
    internal string PreviewText => _previewLabel.Text;
    internal string ErrorText => _errorLabel.Text;
    internal bool IsResolving => _validatedVersion != _inputVersion;

    protected override bool OnFieldSubmitRequested()
    {
        TrySubmit();
        return true;
    }

    protected override void OnCancelRequested() => CloseWithoutResult();

    private void CloseWithoutResult()
    {
        StopResolving();
        ResolvedDestination = null;
        RequestClose();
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

        FullPathPreview = null;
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
            {
                _post(() =>
                {
                    if (!_closed && version == _inputVersion)
                        ApplyResolution(version, inputText, resolution);
                });
            }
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

        FullPathPreview = resolution.ResolvedPath;
        _previewLabel.Text = FullPathPreview is not null
            ? FormatPathPreview(FullPathPreview, _previewWidth)
            : "—";

        _errorLabel.Text = resolution.IsValid
            ? ""
            : TerminalText.Clip(FormatDestinationError(resolution), InnerWidth);

        SetNeedsDraw();

        if (_pendingSubmitVersion != version)
            return;

        _pendingSubmitVersion = null;
        if (!resolution.IsValid || resolution.ResolvedPath is null)
        {
            if (!IsNestedModalOpen)
                _input.SetFocus();
            return;
        }

        if (!string.Equals(inputText, resolution.ResolvedPath, StringComparison.Ordinal))
        {
            var prompt = !Settings.ShowKeyHints
                ? "Review the resolved destination and confirm again."
                : Settings.KeyBindings.GetPrimaryGesture(InputContext.DialogTextField, KeyAction.DialogSubmit) is { } key
                    ? $"Press {key.Format()} again to confirm this target."
                    : "Confirm this target using the action button.";
            _errorLabel.Text = TerminalText.Clip(prompt, InnerWidth);
            if (!IsNestedModalOpen)
                _input.SetFocus();
            SetNeedsDraw();
            return;
        }

        StopResolving();
        ResolvedDestination = resolution.ResolvedPath;
        RequestClose();
    }

    private void TrySubmit()
    {
        if (_closed)
            return;

        var currentText = _input.Text ?? "";

        // If the latest background probe is still running, queue submission for when it arrives (never block UI).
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

        // Confirm the exact previewed path without silently re-interpreting it on submit.
        StopResolving();
        ResolvedDestination = confirmed.ResolvedPath;
        RequestClose();
    }

    private static string FormatDestinationError(DestinationResolution resolution) => resolution.ErrorCode switch
    {
        FileOperationErrorCode.NameAlreadyExists => "Name already exists",
        FileOperationErrorCode.SameObject => "Source and destination are the same path.",
        FileOperationErrorCode.DestinationInsideSource => "Cannot place a folder inside itself.",
        FileOperationErrorCode.ParentNotFound => "Destination folder does not exist.",
        FileOperationErrorCode.AccessDenied => "Access denied.",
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
        Action<Action> post,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        var width = ComputeWidth(app, preferredMax: 76, minWidth: 32);
        using var dialog = new DestinationDialog(
            title,
            actionLabel,
            sourcePath,
            baseDirectory,
            probe,
            post,
            settings,
            width,
            availableCommands);
        app.Run(dialog);
        return dialog.ResolvedDestination;
    }
}

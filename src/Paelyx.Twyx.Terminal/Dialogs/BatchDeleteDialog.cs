using System.Globalization;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class BatchDeleteDialog : BatchReviewDialog
{
    internal BatchDeleteDialog(
        BatchDeletionPlan plan,
        TerminalSettings settings,
        int width,
        int height,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base(plan.Snapshot, BuildTitle(plan.Snapshot),
            plan.Snapshot.Kind == FileOperationKind.Recycle
                ? "Move these items to Recycle Bin?"
                : "Permanent deletion. No undo.",
            ConfirmLabel(plan.Snapshot, width), settings, width, height, availableCommands)
    {
    }

    private static string ConfirmLabel(BatchOperationSnapshot snapshot, int width)
    {
        var isRecycle = snapshot.Kind == FileOperationKind.Recycle;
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

        return confirmLabel;
    }

    private static string BuildTitle(BatchOperationSnapshot snapshot)
    {
        var action = snapshot.Kind == FileOperationKind.Recycle ? "Move to Recycle Bin?" : "Delete permanently?";
        return action;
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

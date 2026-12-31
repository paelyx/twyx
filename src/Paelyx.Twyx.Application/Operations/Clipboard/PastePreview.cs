using Paelyx.Twyx.Application.Operations.Batch;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed record PastePreview(
    FileClipboardSnapshot Clipboard,
    BatchOperationSnapshot Batch,
    BatchTransferValidationResult Validation);

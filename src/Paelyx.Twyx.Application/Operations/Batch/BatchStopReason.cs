namespace Paelyx.Twyx.Application.Operations.Batch;

public enum BatchStopReason
{
    ValidationFailed,
    ValidationCancelled,
    Cancelled,
    PartialCompletion,
    Failed
}

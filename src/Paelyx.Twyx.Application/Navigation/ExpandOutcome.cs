namespace Paelyx.Twyx.Application.Navigation;

internal readonly record struct ExpandOutcome(bool MoveToFirstChild, DirectoryReadRequest? Request)
{
    public static ExpandOutcome None => default;
    public static ExpandOutcome EnterFirstChild => new(MoveToFirstChild: true, Request: null);
    public static ExpandOutcome Started(DirectoryReadRequest request) => new(MoveToFirstChild: false, request);
}

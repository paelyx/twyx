namespace Paelyx.Twyx.Application.Navigation;

public sealed record TabLoadResult(TabSnapshot Tabs, string? Version = null, TabStoreError? Error = null);

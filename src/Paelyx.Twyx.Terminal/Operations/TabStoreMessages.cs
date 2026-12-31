using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Operations;

public static class TabStoreMessages
{
    internal static string LoadFailed(TabStoreError error) =>
        $"Could not restore pinned tabs. {Reason(error)} Changes to pinned tabs will not be saved this session.";

    public static string SaveFailed(TabStoreError error) =>
        $"Could not save pinned tabs. {Reason(error)}";

    private static string Reason(TabStoreError error) => error switch
    {
        TabStoreError.InvalidData => "Invalid tab data in tabs.json.",
        TabStoreError.UnsupportedVersion => "This version of Twyx does not support the format of tabs.json.",
        TabStoreError.AccessDenied => "Access to tabs.json was denied.",
        TabStoreError.Conflict => "Another session changed tabs.json. Its changes were kept.",
        _ => "Check the configuration directory and access to tabs.json."
    };
}

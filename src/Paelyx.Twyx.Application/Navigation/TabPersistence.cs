namespace Paelyx.Twyx.Application.Navigation;

public static class TabPersistence
{
    public static TabStoreError? Run(ITabStore? store, Func<TabSnapshot, TabStoreError?, TabSnapshot> runSession)
    {
        if (store is null)
        {
            runSession(TabSnapshot.Empty, TabStoreError.IoError);
            return null;
        }

        var initial = store.Load();
        var final = runSession(initial.Tabs, initial.Error);
        if (initial.Error is not null || initial.Tabs.HasSameTabs(final))
            return null;

        return store.Save(final, initial.Version);
    }
}

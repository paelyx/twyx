namespace Paelyx.Twyx.Application.Navigation;

public interface ITabStore
{
    TabLoadResult Load();

    // A null version requires the file to still be absent.
    TabStoreError? Save(TabSnapshot tabs, string? expectedVersion);
}

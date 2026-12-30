using Paelyx.Twyx.Application.Favorites;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Favorites;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.FileSystem.Operations.RecycleBin;
using Paelyx.Twyx.Host;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Terminal;

return HostCli.Run(args, Console.Out, Console.Error, RunInteractive);

static int RunInteractive()
{
    var loadResult = SettingsLoader.LoadWithConfigDirectory(SettingsPathEnvironment.Default);
    var operations = new FileSystemOperations();
    var recycleBin = new WindowsRecycleBin();
    var fileLauncher = new WindowsFileLauncher();
    IFavoritesStore favoritesStore = loadResult.ConfigDirectory is { } configDir
        ? new JsonFavoritesStore(Path.Combine(configDir, JsonFavoritesStore.DefaultFileName))
        : new UnavailableFavoritesStore(loadResult.PathError ?? "Could not resolve configuration directory.");
    var session = new NavigationSession(Directory.GetCurrentDirectory(), DirectoryReader.Read, DriveReader.Read, DirectoryReader.Probe, fileLauncher);
    TerminalApp.Run(session, loadResult.Settings, operations, recycleBin, favoritesStore: favoritesStore);
    return 0;
}

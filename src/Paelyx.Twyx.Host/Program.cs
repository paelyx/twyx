using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.FileSystem.Operations.RecycleBin;
using Paelyx.Twyx.Host;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Terminal;

return HostCli.Run(args, Console.Out, Console.Error, RunInteractive);

static int RunInteractive()
{
    var settings = SettingsLoader.Load();
    var operations = new FileSystemOperations();
    var recycleBin = new WindowsRecycleBin();
    var fileLauncher = new WindowsFileLauncher();
    var session = new NavigationSession(Directory.GetCurrentDirectory(), DirectoryReader.Read, DriveReader.Read, DirectoryReader.Probe, fileLauncher);
    TerminalApp.Run(session, settings, operations, recycleBin);
    return 0;
}

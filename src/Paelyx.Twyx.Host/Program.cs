using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.Host;
using Paelyx.Twyx.Terminal;

var settings = SettingsLoader.Load();
var operations = new FileSystemOperations();
var recycleBin = new WindowsRecycleBin();
var session = new NavigationSession(Directory.GetCurrentDirectory(), DirectoryReader.Read);
TerminalApp.Run(session, settings, operations, recycleBin);

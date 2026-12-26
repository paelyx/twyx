using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.FileSystem.Operations.RecycleBin;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Terminal;

var settings = SettingsLoader.Load();
var operations = new FileSystemOperations();
var recycleBin = new WindowsRecycleBin();
var session = new NavigationSession(Directory.GetCurrentDirectory(), DirectoryReader.Read, DriveReader.Read, DirectoryReader.Probe);
TerminalApp.Run(session, settings, operations, recycleBin);

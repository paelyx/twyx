using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.Terminal;

var session = new NavigationSession(Directory.GetCurrentDirectory(), DirectoryReader.Read);
TerminalApp.Run(session);

using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.Terminal;

var navigation = new DirectoryNavigation(Directory.GetCurrentDirectory());
TerminalApp.Run(navigation, DirectoryReader.Read);

using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Navigation;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

public sealed class DriveAndParentNavigationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task DriveSelector_MapsSimulatedDriveRootsToIsolatedTempDirectories()
    {
        var driveX = _root.CreateSubdirectory("DriveX");
        var workX = driveX.CreateSubdirectory("Work");
        File.WriteAllText(Path.Combine(workX.FullName, "note.txt"), "hello");
        var driveY = _root.CreateSubdirectory("DriveY");
        File.WriteAllText(Path.Combine(driveY.FullName, "y-root.txt"), "world");

        var rootMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"X:\"] = driveX.FullName,
            [@"X:\Work"] = workX.FullName,
            [@"Y:\"] = driveY.FullName
        };

        string Translate(string logicalPath)
        {
            if (rootMap.TryGetValue(logicalPath, out var physical))
                return physical;
            if (logicalPath.StartsWith(@"X:\", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(driveX.FullName, logicalPath[3..]);
            if (logicalPath.StartsWith(@"Y:\", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(driveY.FullName, logicalPath[3..]);
            return logicalPath;
        }

        var drives = new DriveListing([new('X', @"X:\"), new('Y', @"Y:\")]);
        using var session = new NavigationSession(
            @"X:\Work",
            (path, token) => DirectoryReader.Read(Translate(path), token),
            _ => drives);
        session.Resize(10);

        await session.StartAsync(action => action(), () => { });
        session.Left.HasParent.Should().BeTrue();
        session.Left.EntryAt(0).Entry.Name.Should().Be("note.txt");

        // Switch Right pane to Y:\ via direct letter
        await session.BeginDriveSelectionAsync(PaneSide.Right);
        await session.ConfirmDriveLetterAsync('Y');
        session.Active.Should().BeSameAs(session.Right);
        session.Right.Path.Should().Be(@"Y:\");
        session.Right.HasParent.Should().BeFalse();
        session.Right.EntryAt(0).Entry.Name.Should().Be("y-root.txt");

        // Switch back to Left, enter [..], press Enter -> climbs to X:\ and selects Work\
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();
        await session.ExecuteAsync(Open);
        session.Left.Path.Should().Be(@"X:\");
        session.Left.HasParent.Should().BeFalse();
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("Work");

        // Open Work\ again, then reselect X via drive bar -> lands at X:\
        await session.ExecuteAsync(Open);
        session.Left.Path.Should().Be(@"X:\Work");
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        await session.ConfirmDriveSelectionAsync();
        session.Left.Path.Should().Be(@"X:\");
        session.Left.HasParent.Should().BeFalse();
    }
}

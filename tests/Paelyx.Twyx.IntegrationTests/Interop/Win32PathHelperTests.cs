using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Interop;

public class Win32PathHelperTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

    [Fact]
    public void ToExtendedPath_PreservesVerbatimTrailingDotAndSpaceSegments()
    {
        var dir = _temp.RootPath;
        Win32PathHelper.ToExtendedPath(Path.Combine(dir, "a")).Should().Be($@"\\?\{dir}\a");
        Win32PathHelper.ToExtendedPath(Path.Combine(dir, "a.")).Should().Be($@"\\?\{dir}\a.");
        Win32PathHelper.ToExtendedPath(Path.Combine(dir, "a ")).Should().Be($@"\\?\{dir}\a ");
        Win32PathHelper.ToExtendedPath($@"{dir}\dir.\a.").Should().Be($@"\\?\{dir}\dir.\a.");
    }

    [Theory]
    [InlineData("dir.")]
    [InlineData("dir ")]
    public async Task Navigation_OpenExpandAndCreateFolderUseSameExactDirectory(string name)
    {
        var plain = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dir")).FullName;
        File.WriteAllText(Path.Combine(plain, "plain-only"), "");
        var exact = Path.Combine(_temp.RootPath, name);
        var extended = Win32PathHelper.ToExtendedPath(exact);
        Directory.CreateDirectory(extended);
        File.WriteAllText(Path.Combine(extended, "exact-only"), "");

        using var session = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        if (session.Active.SelectedEntry!.Value.Entry.Name != name)
            await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.Expand);
        session.Active.EntryAt(session.Active.Cursor!.Value + 1).FullPath.Should().Be(Path.Combine(exact, "exact-only"));
        await session.ExecuteAsync(NavigationCommand.Open);
        var selected = session.Active.SelectedEntry!.Value;
        selected.FullPath.Should().Be(Path.Combine(exact, "exact-only"));
        var result = _ops.CreateDirectory(selected.ParentPath, "created", CancellationToken.None);
        result.Succeeded.Should().BeTrue();
        await session.RefreshAfterOperationAsync(result.RefreshPlan! with { OriginAnchor = session.Active.CaptureAnchor() });

        session.Active.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(exact, "created"));
        Directory.Exists(Path.Combine(extended, "created")).Should().BeTrue();
        Directory.GetFileSystemEntries(plain).Should().Equal(Path.Combine(plain, "plain-only"));
    }

    public void Dispose() => _temp.Dispose();
}

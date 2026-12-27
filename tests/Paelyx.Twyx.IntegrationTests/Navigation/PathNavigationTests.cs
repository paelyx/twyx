using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

public class PathNavigationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Submit_OpensDirectoryOrSelectsFileWithSpacesAndUnicode(bool selectFile)
    {
        using var temp = new TempTestDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(temp.RootPath, "Release 文字")).FullName;
        var file = Path.Combine(directory, "Отчёт 1.txt");
        File.WriteAllText(file, "sample");
        Directory.CreateDirectory(Path.Combine(directory, "Alpha"));
        using var session = await Prepare(temp);
        using var navigation = session.TryBeginGoToPath()!;
        var input = selectFile ? file : Path.GetRelativePath(temp.RootPath, directory);

        await navigation.SubmitAsync(input, error => error.Should().BeNull());

        session.Active.Path.Should().Be(directory);
        session.Active.SelectedEntry!.Value.FullPath.Should().Be(selectFile ? file : Path.Combine(directory, "Alpha"));
        session.Inactive.Path.Should().Be(temp.RootPath);
    }

    [Fact]
    public async Task Submit_ShortPathSelectsLongFileName()
    {
        using var temp = new TempTestDirectory();
        var file = Path.Combine(temp.RootPath, "Project Summary December.txt");
        File.WriteAllText(file, "sample");
        var buffer = new char[1024];
        var length = GetShortPathNameW(file, buffer, buffer.Length);
        length.Should().BeInRange(1, buffer.Length - 1);
        // Windows returns the original name on volumes with 8.3 name creation disabled.
        var alias = Path.GetFileName(new string(buffer, 0, length));
        using var session = await Prepare(temp);
        using var navigation = session.TryBeginGoToPath()!;

        await navigation.SubmitAsync(alias, error => error.Should().BeNull());

        session.Active.SelectedEntry!.Value.FullPath.Should().Be(file);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetShortPathNameW(string longPath, [Out] char[] shortPath, int capacity);

    [Theory]
    [InlineData("data.")]
    [InlineData("data ")]
    public async Task Submit_UsesExactDirectoryWhenNamesDifferByTrailingDotOrSpace(string name)
    {
        using var temp = new TempTestDirectory();
        Directory.CreateDirectory(Path.Combine(temp.RootPath, "data"));
        var path = Path.Combine(temp.RootPath, name);
        var extended = Win32PathHelper.ToExtendedPath(path);
        Directory.CreateDirectory(extended);
        File.WriteAllText(Path.Combine(extended, "exact.txt"), "");
        using var session = await Prepare(temp);
        using var navigation = session.TryBeginGoToPath()!;

        await navigation.SubmitAsync(name, error => error.Should().BeNull());

        session.Active.Path.Should().Be(path);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("exact.txt");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MixedCasePath_FollowsRenameOrDeletionFromOtherPane(bool rename)
    {
        using var temp = new TempTestDirectory();
        var original = Directory.CreateDirectory(Path.Combine(temp.RootPath, "Projects")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(original, "App")).FullName;
        var renamed = Path.Combine(temp.RootPath, "Renamed");
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(temp.RootPath, DirectoryReader.Read, probe: DirectoryReader.Probe);
        session.Resize(5);
        await session.StartAsync(posted.Enqueue, () => { });
        posted.TryDequeue(out var initial).Should().BeTrue();
        initial!();
        using var navigation = session.TryBeginGoToPath()!;
        await navigation.SubmitAsync(child.ToLowerInvariant(), error => error.Should().BeNull());
        posted.TryDequeue(out var apply).Should().BeTrue();
        apply!();
        session.Left.Path.Should().Be(child);

        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        var source = session.Right.SelectedEntry!.Value.FullPath;
        if (rename)
            Directory.Move(source, renamed);
        else
        {
            Directory.Delete(child);
            Directory.Delete(source);
        }

        var plan = rename
            ? new OperationRefreshPlan([temp.RootPath], RenamedPath: new PathRename(source, renamed))
            : new OperationRefreshPlan([temp.RootPath], DeletedPath: source);
        await session.RefreshAfterOperationAsync(plan);
        while (posted.TryDequeue(out var action))
            action();

        session.Left.Path.Should().Be(rename ? Path.Combine(renamed, "App") : temp.RootPath);
        session.Left.RefreshError.Should().BeNull();
        session.Right.Path.Should().Be(temp.RootPath);
    }

    [Fact]
    public void Probe_ReturnsStoredFileNameAndKeepsJunctionInPath()
    {
        using var temp = new TempTestDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(temp.RootPath, "Target")).FullName;
        File.WriteAllText(Path.Combine(directory, "ReadMe.txt"), "file");
        var link = Path.Combine(temp.RootPath, "Link");
        temp.CreateJunction(link, directory);

        var result = DirectoryReader.Probe(Path.Combine(temp.RootPath, "link", "readme.txt"), CancellationToken.None);

        result.Should().Be(new PathProbeResult(PathTarget.File, Path.Combine(link, "ReadMe.txt")));
    }

    [Fact]
    public async Task MissingPath_ReportsNotFoundAndKeepsCurrentDirectory()
    {
        using var temp = new TempTestDirectory();
        using var session = await Prepare(temp);
        using var navigation = session.TryBeginGoToPath()!;
        PathNavigationError? result = null;

        await navigation.SubmitAsync("missing", error => result = error);

        result.Should().Be(PathNavigationError.NotFound);
        session.Active.Path.Should().Be(temp.RootPath);
    }

    [Fact]
    public void Probe_CancelledBeforeReading_ThrowsCancellation()
    {
        using var temp = new TempTestDirectory();
        var token = new CancellationToken(canceled: true);
        Action probe = () => DirectoryReader.Probe(temp.RootPath, token);

        probe.Should().Throw<OperationCanceledException>().Which.CancellationToken.Should().Be(token);
    }

    private static async Task<NavigationSession> Prepare(TempTestDirectory temp)
    {
        var session = new NavigationSession(temp.RootPath, DirectoryReader.Read, probe: DirectoryReader.Probe);
        session.Resize(3);
        await session.StartAsync(action => action(), () => { });
        return session;
    }
}

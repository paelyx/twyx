using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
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
        using var navigation = session.BeginGoToPath();
        var input = selectFile ? file : Path.GetRelativePath(temp.RootPath, directory);

        await navigation.SubmitAsync(input, error => error.Should().BeNull());

        session.Active.Path.Should().Be(directory);
        session.Active.SelectedEntry!.Value.FullPath.Should().Be(selectFile ? file : Path.Combine(directory, "Alpha"));
        session.Inactive.Path.Should().Be(temp.RootPath);
    }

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
        using var navigation = session.BeginGoToPath();

        await navigation.SubmitAsync(name, error => error.Should().BeNull());

        session.Active.Path.Should().Be(path);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("exact.txt");
    }

    [Fact]
    public async Task MissingPath_ReportsNotFoundAndKeepsCurrentDirectory()
    {
        using var temp = new TempTestDirectory();
        using var session = await Prepare(temp);
        using var navigation = session.BeginGoToPath();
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

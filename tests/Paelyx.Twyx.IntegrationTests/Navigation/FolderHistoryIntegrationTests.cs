using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

public sealed class FolderHistoryIntegrationTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task History_SkipsDeletedOrReplacedFolderWithoutLaunchingFile()
    {
        var dirA = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "A")).FullName;
        var dirB = Directory.CreateDirectory(Path.Combine(dirA, "B")).FullName;
        var dirC = Directory.CreateDirectory(Path.Combine(dirB, "C")).FullName;
        var dirD = Directory.CreateDirectory(Path.Combine(dirA, "D")).FullName;
        File.WriteAllText(Path.Combine(dirA, "a.txt"), "a");
        File.WriteAllText(Path.Combine(dirC, "c.txt"), "c");
        File.WriteAllText(Path.Combine(dirD, "d.txt"), "d");

        var launcher = new IntegrationFakeFileLauncher();
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            dirA,
            DirectoryReader.Read,
            fileLauncher: launcher);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Navigate A -> B -> C
        await session.ExecuteAsync(Open); // B
        Drain(posted);
        session.Left.Path.Should().Be(dirB);
        await session.ExecuteAsync(Open); // C
        Drain(posted);
        session.Left.Path.Should().Be(dirC);

        // Replace C's parent B? First move to D via Parent -> Parent -> Open D, keeping B & C in history?
        // Easier: navigate A -> D, make another folder E. Instead: test replacing B with a file after going A -> B -> D.
        await session.ExecuteAsync(HistoryBack); // B
        Drain(posted);
        await session.ExecuteAsync(HistoryBack); // A
        Drain(posted);

        // Go A -> B -> C again, then delete C and go Back -> A -> Forward skips C?
        // Test exact plan scenario: delete B while sitting in C (so B is unavailable), keep A accessible.
        await session.ExecuteAsync(HistoryForward); // B
        Drain(posted);
        await session.ExecuteAsync(HistoryForward); // C
        Drain(posted);
        session.Left.Path.Should().Be(dirC);

        // Remove C first, then delete B and create a regular file named B.
        Directory.Delete(dirC, recursive: true);
        Directory.Delete(dirB, recursive: true);
        File.WriteAllText(dirB, "not a directory");

        // Back #1 attempts B (now a file!) -> fails cleanly without launching, stays on C, removes B.
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(dirC);
        session.Left.OpenError.Should().NotBeNull();
        launcher.Calls.Should().BeEmpty();

        // Back #2 skips straight to A!
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(dirA);
        session.Left.OpenError.Should().BeNull();

        // Forward attempts deleted C -> fails cleanly, stays on A, removes C.
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        session.Left.Path.Should().Be(dirA);
        session.Left.OpenError.Should().NotBeNull();

        // Forward is now at boundary (no-op).
        await session.ExecuteAsync(HistoryForward);
        posted.Should().BeEmpty();
        launcher.Calls.Should().BeEmpty();
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }

    private sealed class IntegrationFakeFileLauncher : IFileLauncher
    {
        public List<string> Calls { get; } = [];

        public FileLaunchResult Open(string fullPath)
        {
            Calls.Add(fullPath);
            return FileLaunchResult.Success;
        }
    }
}

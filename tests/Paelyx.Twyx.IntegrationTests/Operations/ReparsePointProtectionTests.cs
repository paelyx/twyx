using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Operations;

public class ReparsePointProtectionTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

    [Fact]
    public void Operations_RejectDirectoryJunctionWithoutTouchingJunctionOrTarget()
    {
        var target = Path.Combine(_temp.RootPath, "real-target");
        var junction = Path.Combine(_temp.RootPath, "my-junction");
        Directory.CreateDirectory(target);
        var payload = Path.Combine(target, "precious.txt");
        File.WriteAllText(payload, "do not touch");

        _temp.CreateJunction(junction, target);

        _ops.Copy(junction, Path.Combine(_temp.RootPath, "j-copy"), _ => { }, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        _ops.Move(junction, Path.Combine(_temp.RootPath, "j-move"), _ => { }, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        _ops.Rename(junction, "j-renamed", isDirectory: true, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        _ops.PrepareDeletion(junction, true, FileOperationKind.DeletePermanently, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        _ops.PrepareDeletion(junction, true, FileOperationKind.Recycle, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        Directory.Exists(junction).Should().BeTrue();
        File.ReadAllText(payload).Should().Be("do not touch");
    }

    public void Dispose() => _temp.Dispose();
}

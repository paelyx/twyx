using System.ComponentModel;
using System.Diagnostics;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Navigation;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

public sealed class WindowsFileLauncherTests
{
    [Theory]
    [InlineData(@"C:\Work\Отчёт 1.txt")]
    [InlineData(@"C:\Dir & Name\file $100% !test!.xlsx")]
    [InlineData(@"\\server\share\folder\report (final).pdf")]
    public void Open_PassesExactAbsolutePathWithShellExecuteAndNoVerbOrArguments(string path)
    {
        ProcessStartInfo? captured = null;
        var calls = 0;
        var launcher = new WindowsFileLauncher(info =>
        {
            calls++;
            captured = info;
            return null;
        });

        var result = launcher.Open(path);

        result.Should().Be(FileLaunchResult.Success);
        calls.Should().Be(1);
        captured.Should().NotBeNull();
        captured!.FileName.Should().Be(path);
        captured.UseShellExecute.Should().BeTrue();
        captured.Verb.Should().BeEmpty();
        captured.Arguments.Should().BeEmpty();
    }

    [Fact]
    public void Open_DisposesReturnedProcessWithoutWaiting()
    {
        using var dummy = new TrackingProcess();
        var launcher = new WindowsFileLauncher(_ => dummy);

        var result = launcher.Open(@"C:\Work\doc.txt");

        result.Should().Be(FileLaunchResult.Success);
        dummy.WasDisposed.Should().BeTrue();
    }

    [Theory]
    [InlineData(Win32Constants.ErrorNoAssociation, "Нет сопоставления", FileLaunchError.NoAssociation)]
    [InlineData(Win32Constants.ErrorFileNotFound, "Файл не найден", FileLaunchError.NotFound)]
    [InlineData(Win32Constants.ErrorPathNotFound, "Путь не найден", FileLaunchError.NotFound)]
    [InlineData(Win32Constants.ErrorAccessDenied, "Отказано в доступе", FileLaunchError.AccessDenied)]
    [InlineData(Win32Constants.ErrorSharingViolation, "Файл занят", FileLaunchError.Failed)]
    [InlineData(99999, "Access denied", FileLaunchError.Failed)]
    public void Open_MapsWin32ErrorCodesWithoutParsingLocalizedMessage(
        int nativeErrorCode,
        string localizedMessage,
        FileLaunchError expected)
    {
        var launcher = new WindowsFileLauncher(_ => throw new Win32Exception(nativeErrorCode, localizedMessage));

        var result = launcher.Open(@"C:\Work\doc.txt");

        result.Should().Be(FileLaunchResult.Failure(expected));
    }

    [Fact]
    public void Open_MapsManagedExceptionsToTypedErrors()
    {
        WindowsFileLauncher.MapError(new FileNotFoundException("missing")).Should().Be(FileLaunchError.NotFound);
        WindowsFileLauncher.MapError(new DirectoryNotFoundException("missing dir")).Should().Be(FileLaunchError.NotFound);
        WindowsFileLauncher.MapError(new UnauthorizedAccessException("denied")).Should().Be(FileLaunchError.AccessDenied);
        WindowsFileLauncher.MapError(new InvalidOperationException("unknown")).Should().Be(FileLaunchError.Failed);
    }

    private sealed class TrackingProcess : Process
    {
        public bool WasDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                WasDisposed = true;
            base.Dispose(disposing);
        }
    }
}

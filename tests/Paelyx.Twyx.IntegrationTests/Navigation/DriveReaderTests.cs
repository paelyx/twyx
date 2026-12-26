using System.Security;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Navigation;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

public sealed class DriveReaderTests
{
    [Fact]
    public void Read_NormalizesSortsAndSkipsNonDriveRoots()
    {
        var testData = new Builder()
            .WithRoots("e:\\", "c:", "D:\\", "", "/", @"\\server\share", "1:\\", "x")
            .WithExpectedDrives(('C', @"C:\"), ('D', @"D:\"), ('E', @"E:\"));

        var listing = DriveReader.Read(() => testData.Roots, CancellationToken.None);

        listing.Failed.Should().BeFalse();
        listing.Drives.Should().Equal(testData.ExpectedDrives);
    }

    [Theory]
    [InlineData]
    [InlineData("", "/", @"\\server\share", "1:\\")]
    public void Read_ReturnsEmptyWhenNoValidDrivesExist(params string[] roots)
    {
        var listing = DriveReader.Read(() => roots, CancellationToken.None);

        listing.Should().Be(DriveListing.Empty);
        listing.Failed.Should().BeFalse();
        listing.Drives.Should().BeEmpty();
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(SecurityException))]
    [InlineData(typeof(NotSupportedException))]
    public void Read_ReturnsFailureOnExpectedExceptions(Type exceptionType)
    {
        var exception = (Exception)Activator.CreateInstance(exceptionType)!;

        var listing = DriveReader.Read(() => throw exception, CancellationToken.None);

        listing.Should().Be(DriveListing.Failure);
        listing.Failed.Should().BeTrue();
        listing.Drives.Should().BeEmpty();
    }

    [Fact]
    public void Read_PreCanceledTokenThrowsWithoutCallingProvider()
    {
        var called = false;
        var token = new CancellationToken(canceled: true);

        FluentActions.Invoking(() => DriveReader.Read(() =>
        {
            called = true;
            return [@"C:\"];
        }, token)).Should().Throw<OperationCanceledException>();

        called.Should().BeFalse();
    }

    [Fact]
    public void Read_CanceledDuringIterationThrows()
    {
        using var cts = new CancellationTokenSource();

        FluentActions.Invoking(() => DriveReader.Read(() =>
        {
            cts.Cancel();
            return [@"C:\", @"D:\"];
        }, cts.Token)).Should().Throw<OperationCanceledException>();
    }

    private sealed class Builder
    {
        public string[] Roots { get; private set; } = [];
        public List<DriveEntry> ExpectedDrives { get; } = [];

        public Builder WithRoots(params string[] roots)
        {
            Roots = roots;
            return this;
        }

        public Builder WithExpectedDrives(params (char Letter, string RootPath)[] drives)
        {
            ExpectedDrives.AddRange(drives.Select(d => new DriveEntry(d.Letter, d.RootPath)));
            return this;
        }
    }
}

using FluentAssertions;
using Paelyx.Twyx.Application.Operations.Validation;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Application.Operations;

public class EntryNameValidatorTests
{
    [Theory]
    [InlineData("notes.txt")]
    [InlineData("main.cs")]
    [InlineData(".gitignore")]
    [InlineData("LICENSE")]
    [InlineData(".env")]
    [InlineData(".env.local")]
    [InlineData("отчёт.txt")]
    [InlineData("release.1.0")]
    [InlineData("photo-👩‍💻.png")]
    public void ValidateSingleName_AcceptsValidNames(string name)
    {
        EntryNameValidator.ValidateSingleName(name).Should().BeNull();
    }

    [Theory]
    [InlineData("", NameValidationError.Empty)]
    [InlineData(".", NameValidationError.DotName)]
    [InlineData("..", NameValidationError.DotName)]
    [InlineData(@"a\b", NameValidationError.ContainsSeparator)]
    [InlineData("a/b", NameValidationError.ContainsSeparator)]
    [InlineData("a:b", NameValidationError.InvalidCharacters)]
    [InlineData("a*b", NameValidationError.InvalidCharacters)]
    [InlineData("a?b", NameValidationError.InvalidCharacters)]
    [InlineData("bad\u0001name", NameValidationError.InvalidCharacters)]
    [InlineData("bad\u001Fname", NameValidationError.InvalidCharacters)]
    [InlineData("trailing ", NameValidationError.TrailingDotOrSpace)]
    [InlineData("trailing.", NameValidationError.TrailingDotOrSpace)]
    [InlineData("CON", NameValidationError.ReservedDeviceName)]
    [InlineData("CON.txt", NameValidationError.ReservedDeviceName)]
    [InlineData("NUL.md", NameValidationError.ReservedDeviceName)]
    [InlineData("COM1.log", NameValidationError.ReservedDeviceName)]
    [InlineData("COM¹.log", NameValidationError.ReservedDeviceName)]
    [InlineData("com²", NameValidationError.ReservedDeviceName)]
    [InlineData("COM³ .txt", NameValidationError.ReservedDeviceName)]
    [InlineData("lpt¹", NameValidationError.ReservedDeviceName)]
    [InlineData("LPT².log", NameValidationError.ReservedDeviceName)]
    [InlineData("LPT³ .txt", NameValidationError.ReservedDeviceName)]
    [InlineData("lpt9.dat", NameValidationError.ReservedDeviceName)]
    [InlineData("AUX .txt", NameValidationError.ReservedDeviceName)]
    public void ValidateSingleName_RejectsInvalidAndReservedNames(string name, NameValidationError expected)
    {
        EntryNameValidator.ValidateSingleName(name).Should().Be(expected);
    }

    [Theory]
    [InlineData("отчёт.txt", false, "отчёт")]
    [InlineData("archive.tar.gz", false, "archive.tar")]
    [InlineData(".env", false, ".env")]
    [InlineData(".env.local", false, ".env")]
    [InlineData("README", false, "README")]
    [InlineData("release.1.0", true, "release.1.0")]
    [InlineData("отчёт👩‍💻.txt", false, "отчёт👩‍💻")]
    public void RenameSelection_SelectsStemForFilesAndFullNameForDirectories(string name, bool isDirectory, string expectedSelected)
    {
        var stemChars = RenameSelection.GetStemLengthInChars(name, isDirectory);
        name[..stemChars].Should().Be(expectedSelected);
    }
}

using System.Text;
using FluentAssertions;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Host;

public class SettingsRecoveryTests : IDisposable
{
    private const string Original = """{"schemaVersion":1,"ui":{"showKeyHints":false},"keybindings":null}""";
    private const string EditorSave = """{"schemaVersion":1,"extra":2}""";
    private const string LaterSave = """{"schemaVersion":1,"extra":3}""";
    private readonly TempTestDirectory _temp = new();
    private readonly SettingsPathEnvironment _environment;
    private readonly string _path;

    public SettingsRecoveryTests()
    {
        var root = _temp.RootPath;
        _environment = SettingsPathEnvironment.ForTest(Path.Combine(root, "app"), root, Path.Combine(root, "profile"));
        _path = Path.Combine(root, "settings.json");
    }

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialReplacement_RestoresOriginalUnlessAnotherWriterCreatedTheTarget(bool concurrentSave)
    {
        File.WriteAllText(_path, Original);
        var store = new SettingsFileStore(replaceExistingFile: (_, target, backup) =>
        {
            File.Move(target, backup);
            if (concurrentSave)
                File.WriteAllText(target, EditorSave);
            throw new IOException("Partial replacement", unchecked((int)0x80070499));
        });

        var result = KeybindingsResetter.Reset(_environment, store);

        result.Succeeded.Should().BeFalse();
        File.ReadAllText(_path).Should().Be(concurrentSave ? EditorSave : Original);
        if (concurrentSave)
        {
            var backup = Directory.GetFiles(_temp.RootPath, "*.bak").Single();
            result.Error.Should().Contain(backup);
            File.ReadAllText(backup).Should().Be(Original);
        }
        else
        {
            Directory.GetFiles(_temp.RootPath).Should().Equal(_path);
            SettingsLoader.LoadWithConfigDirectory(_environment).Settings.ShowKeyHints.Should().BeFalse();
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Rollback_PreservesConcurrentEditsEvenIfReplacementFails(bool partialFailure, bool lateSave)
    {
        File.WriteAllText(_path, Original);
        var calls = 0;
        var store = new SettingsFileStore(replaceExistingFile: (source, target, backup) =>
        {
            if (++calls == 1 || lateSave)
                File.WriteAllText(target, calls == 1 ? EditorSave : LaterSave);
            if (calls == 2 && partialFailure)
            {
                File.Move(target, backup);
                throw new IOException("Partial rollback", unchecked((int)0x80070499));
            }
            File.Replace(source, target, backup);
        });

        var result = KeybindingsResetter.Reset(_environment, store);

        result.Succeeded.Should().BeFalse();
        calls.Should().Be(2);
        File.ReadAllText(_path).Should().Be(partialFailure && lateSave ? LaterSave : EditorSave);
        if (!lateSave)
        {
            Directory.GetFiles(_temp.RootPath).Should().Equal(_path);
            return;
        }
        var backup = Directory.GetFiles(_temp.RootPath, "*.bak").Single();
        File.ReadAllText(backup).Should().Be(partialFailure ? EditorSave : LaterSave);
        result.Error.Should().Contain(backup).And.Contain(partialFailure ? "Rollback failed" : "later edit");
    }

    [Fact]
    public void LockedBackup_ReportsCompletedReplacementAndRetainsBothFiles()
    {
        File.WriteAllText(_path, Original);
        FileStream? held = null;
        var store = new SettingsFileStore(replaceExistingFile: (source, target, backup) =>
        {
            File.Replace(source, target, backup);
            held = File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.None);
        });

        KeybindingsResetResult result;
        try
        {
            result = KeybindingsResetter.Reset(_environment, store);
        }
        finally
        {
            held?.Dispose();
        }

        result.Succeeded.Should().BeFalse();
        var backup = Directory.GetFiles(_temp.RootPath, "*.bak").Single();
        result.Error.Should().Contain("was replaced").And.Contain(backup);
        File.ReadAllText(backup).Should().Be(Original);
        File.ReadAllText(_path).Should().Contain("showKeybindings");
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("utf-32BE")]
    public void StartupAndReset_PreserveBomEncodingAndUnrelatedSettings(string encodingName)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        const string comment = "/* café 🗂 */";
        File.WriteAllText(_path, comment + Original, encoding);
        SettingsLoader.LoadWithConfigDirectory(_environment).Settings.ShowKeyHints.Should().BeFalse();

        var result = KeybindingsResetter.Reset(_environment);

        result.Succeeded.Should().BeTrue(result.Error);
        var bytes = File.ReadAllBytes(_path);
        bytes.Should().StartWith(encoding.GetPreamble());
        encoding.GetString(bytes).Should().Contain(comment).And.Contain("showKeybindings");
        SettingsLoader.LoadWithConfigDirectory(_environment).Settings.ShowKeyHints.Should().BeFalse();
        KeybindingsResetter.Reset(_environment).Succeeded.Should().BeTrue();
        File.ReadAllBytes(_path).Should().Equal(bytes);
    }
}

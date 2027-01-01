using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Host;

public class ResetKeybindingsProcessTests
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData("--help")]
    [InlineData("--version")]
    [InlineData("--reset-keybindings")]
    public void NonInteractiveCommands_LeaveLockedTabAndFavoriteFilesAlone(string command)
    {
        using var temp = new TempTestDirectory();
        var app = CopyHostBuildTo(Path.Combine(temp.RootPath, "app"));
        var config = Directory.CreateDirectory(Path.Combine(temp.RootPath, "config")).FullName;
        var tabs = Path.Combine(config, "tabs.json");
        var favorites = Path.Combine(config, "favorites.json");
        File.WriteAllText(tabs, "original tabs");
        File.WriteAllText(favorites, "original favorites");

        using (File.Open(tabs, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(favorites, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = RunHost(app, temp.RootPath, [command], config);
            result.ExitCode.Should().Be(0);
            result.Stderr.Should().BeEmpty();
        }

        File.ReadAllText(tabs).Should().Be("original tabs");
        File.ReadAllText(favorites).Should().Be("original favorites");
        File.Exists(tabs + ".lock").Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Version_FromDifferentWorkingDirectoryExitsWithoutCreatingSettings(bool portable)
    {
        using var temp = new TempTestDirectory();
        var app = CopyHostBuildTo(Path.Combine(temp.RootPath, "app"));
        var config = Path.Combine(temp.RootPath, "config");
        if (portable)
            File.WriteAllText(Path.Combine(app, "portable"), "");
        var version = FileVersionInfo.GetVersionInfo(Path.Combine(app, "Paelyx.Twyx.Host.dll")).ProductVersion!.Split('+')[0];

        var result = RunHost(app, temp.RootPath, ["--version"], config);

        result.Should().Be((0, $"twyx {version}{Environment.NewLine}", ""));
        File.Exists(Path.Combine(app, "settings.json")).Should().BeFalse();
        File.Exists(Path.Combine(temp.RootPath, "settings.json")).Should().BeFalse();
        Directory.Exists(config).Should().BeFalse();
    }

    [Fact]
    public void ResetKeybindings_RealProcessCreatesDefaultsFromDifferentCwdAndIsIdempotent()
    {
        using var temp = new TempTestDirectory();
        var appDir = CopyHostBuildTo(Path.Combine(temp.RootPath, "app"));
        var cwdDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "cwd")).FullName;
        var overrideDir = Path.Combine(temp.RootPath, "override");
        var settingsPath = Path.Combine(overrideDir, "settings.json");

        var first = RunHost(appDir, cwdDir, ["--reset-keybindings"], configDirOverride: overrideDir);

        first.ExitCode.Should().Be(0, first.Stderr);
        first.Stdout.Trim().Should().Be(settingsPath);
        first.Stderr.Should().BeEmpty();
        File.Exists(settingsPath).Should().BeTrue();
        File.Exists(Path.Combine(appDir, "settings.json")).Should().BeFalse();
        File.Exists(Path.Combine(cwdDir, "settings.json")).Should().BeFalse();

        var createdBytes = File.ReadAllBytes(settingsPath);
        using (var doc = JsonDocument.Parse(createdBytes))
        {
            var kb = doc.RootElement.GetProperty("keybindings");
            kb.GetProperty("showKeybindings").GetString().Should().Be("F1");
            kb.GetProperty("sortByName").GetString().Should().Be("Alt+N");
            kb.GetProperty("sortByType").GetString().Should().Be("Alt+T");
            kb.GetProperty("sortByDate").GetString().Should().Be("Alt+D");
            kb.GetProperty("sortBySize").GetString().Should().Be("Alt+S");
            kb.GetProperty("toggleMarkAndAdvance").GetString().Should().Be("Shift+Down");
            kb.GetProperty("toggleMarkAndRetreat").GetString().Should().Be("Shift+Up");
            kb.GetProperty("copyFiles").GetString().Should().Be("Ctrl+C");
            kb.GetProperty("cutFiles").GetString().Should().Be("Ctrl+X");
            kb.GetProperty("pasteFiles").GetString().Should().Be("Ctrl+V");
            kb.GetProperty("collapseAll").GetString().Should().Be("Shift+Left");
            kb.GetProperty("openInRightPane").GetString().Should().Be("Ctrl+Right");
            kb.GetProperty("openInLeftPane").GetString().Should().Be("Ctrl+Left");
            kb.GetProperty("historyBack").GetString().Should().Be("Alt+[");
            kb.GetProperty("historyForward").GetString().Should().Be("Alt+]");
            kb.GetProperty("newFile").GetString().Should().Be("Ctrl+N");
        }

        // Idempotent second run leaves exact same bytes
        var second = RunHost(appDir, cwdDir, ["--reset-keybindings"], configDirOverride: overrideDir);
        second.ExitCode.Should().Be(0, second.Stderr);
        second.Stdout.Trim().Should().Be(settingsPath);
        File.ReadAllBytes(settingsPath).Should().Equal(createdBytes);
    }

    [Fact]
    public void ResetKeybindings_RealProcessPortableMarkerTakesPrecedenceOverInvalidOverride()
    {
        using var temp = new TempTestDirectory();
        var appDir = CopyHostBuildTo(Path.Combine(temp.RootPath, "app"));
        var cwdDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "cwd")).FullName;
        var unusedOverrideDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "unused-override")).FullName;
        var unusedOverrideFile = Path.Combine(unusedOverrideDir, "settings.json");
        var untouchedBytes = """{ "schemaVersion": 1, "ui": { "showKeyHints": false } }"""u8.ToArray();
        File.WriteAllBytes(unusedOverrideFile, untouchedBytes);

        // Place portable marker next to isolated EXE copy and pre-populate portable settings with broken keybindings
        File.WriteAllText(Path.Combine(appDir, "portable"), "");
        var portableSettings = Path.Combine(appDir, "settings.json");
        File.WriteAllText(portableSettings, """
            {
              // portable config comment
              "schemaVersion": 1,
              "keybindings": {
                "quit": null,
                "copy": "INVALID"
              },
              "ui": { "showKeyHints": false }
            }
            """);

        // Pass an INVALID relative TWYX_CONFIG_DIR — portable marker MUST bypass override validation
        var result = RunHost(appDir, cwdDir, ["--reset-keybindings"], configDirOverride: "relative\\invalid");

        result.ExitCode.Should().Be(0, result.Stderr);
        result.Stdout.Trim().Should().Be(portableSettings);
        result.Stderr.Should().BeEmpty();

        var text = File.ReadAllText(portableSettings);
        text.Should().Contain("// portable config comment");
        text.Should().Contain("\"showKeyHints\": false");
        text.Should().Contain("\"quit\": \"Ctrl+Q\"");
        text.Should().Contain("\"showKeybindings\": \"F1\"");
        File.ReadAllBytes(unusedOverrideFile).Should().Equal(untouchedBytes);
    }

    [Fact]
    public void ResetKeybindings_RealProcessFailsOnRelativeOverrideOrCorruptJsonAndPreservesOriginalBytes()
    {
        using var temp = new TempTestDirectory();
        var appDir = CopyHostBuildTo(Path.Combine(temp.RootPath, "app"));
        var cwdDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "cwd")).FullName;
        var overrideDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "override")).FullName;
        var settingsPath = Path.Combine(overrideDir, "settings.json");

        // Relative override without portable marker fails cleanly
        var badOverride = RunHost(appDir, cwdDir, ["--reset-keybindings"], configDirOverride: "relative\\dir");
        badOverride.ExitCode.Should().NotBe(0);
        badOverride.Stdout.Should().BeEmpty();
        badOverride.Stderr.Should().Contain("TWYX_CONFIG_DIR");

        // Corrupt JSON leaves original bytes untouched and prints actionable stderr
        var corruptBytes = Encoding.UTF8.GetBytes("{ not valid json");
        File.WriteAllBytes(settingsPath, corruptBytes);
        var corruptRun = RunHost(appDir, cwdDir, ["--reset-keybindings"], configDirOverride: overrideDir);
        corruptRun.ExitCode.Should().NotBe(0);
        corruptRun.Stdout.Should().BeEmpty();
        corruptRun.Stderr.Should().Contain("Error:").And.Contain(settingsPath).And.Contain("How to fix:");
        File.ReadAllBytes(settingsPath).Should().Equal(corruptBytes);
        Directory.GetFiles(overrideDir).Should().Equal(settingsPath);

        // --help exits 0 without touching settings
        var helpRun = RunHost(appDir, cwdDir, ["--help"], configDirOverride: "relative\\dir");
        helpRun.ExitCode.Should().Be(0);
        helpRun.Stdout.Should().ContainAll("--reset-keybindings", "F1", "null", "explicit user binding", "two explicit bindings");
        helpRun.Stderr.Should().BeEmpty();
    }

    private static string CopyHostBuildTo(string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        var sourceDir = AppContext.BaseDirectory;
        var hostExe = Path.Combine(sourceDir, "Paelyx.Twyx.Host.exe");
        File.Exists(hostExe).Should().BeTrue($"Host executable should exist at {hostExe}");

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("portable", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("settings.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(file, Path.Combine(destinationDir, name), overwrite: true);
        }

        return destinationDir;
    }

    private static (int ExitCode, string Stdout, string Stderr) RunHost(
        string appDir,
        string workingDir,
        string[] args,
        string? configDirOverride)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(appDir, "Paelyx.Twyx.Host.exe"),
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);

        if (configDirOverride is not null)
            startInfo.Environment["TWYX_CONFIG_DIR"] = configDirOverride;
        else
            startInfo.Environment.Remove("TWYX_CONFIG_DIR");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Paelyx.Twyx.Host.exe.");
        process.StandardInput.Close();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        var exited = process.WaitForExit((int)ProcessTimeout.TotalMilliseconds);
        if (!exited)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"Paelyx.Twyx.Host.exe did not exit within {ProcessTimeout}.");
        }

        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }
}

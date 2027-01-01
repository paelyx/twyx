using System.Text;
using System.Text.Json;
using FluentAssertions;
using Paelyx.Twyx.Host;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Terminal.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Host;

public class SettingsPathAndResetTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("twyx-matrix-");
    private readonly string _appDir;
    private readonly string _overrideDir;
    private readonly string _appDataDir;

    public SettingsPathAndResetTests()
    {
        _appDir = Path.Combine(_root.FullName, "app");
        _overrideDir = Path.Combine(_root.FullName, "override");
        _appDataDir = Path.Combine(_root.FullName, "appdata");
        Directory.CreateDirectory(_appDir);
    }

    private string PortableSettingsPath => Path.Combine(_appDir, "settings.json");
    private string OverrideSettingsPath => Path.Combine(_overrideDir, "settings.json");
    private string ProfileSettingsPath => Path.Combine(_appDataDir, "Paelyx", "Twyx", "settings.json");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("VALID_OVERRIDE")]
    [InlineData("relative\\path")]
    [InlineData("   ")]
    public void Matrix_PortableMarkerSelectsPortableFileAndIgnoresOverrideForStartupAndReset(string? overrideToken)
    {
        File.WriteAllText(Path.Combine(_appDir, "portable"), "");
        var overrideValue = overrideToken == "VALID_OVERRIDE" ? _overrideDir : overrideToken;
        var env = SettingsPathEnvironment.ForTest(_appDir, overrideValue, _appDataDir);

        // Seed unselected locations with distinct bytes that must remain untouched
        Directory.CreateDirectory(_overrideDir);
        Directory.CreateDirectory(Path.GetDirectoryName(ProfileSettingsPath)!);
        var overrideOriginal = """{ "schemaVersion": 1, "ui": { "showKeyHints": false }, "marker": "override" }"""u8.ToArray();
        var profileOriginal = """{ "schemaVersion": 1, "ui": { "showKeyHints": false }, "marker": "profile" }"""u8.ToArray();
        File.WriteAllBytes(OverrideSettingsPath, overrideOriginal);
        File.WriteAllBytes(ProfileSettingsPath, profileOriginal);

        SettingsPathResolver.TryResolve(env, out var resolved, out var err).Should().BeTrue(err);
        resolved.Should().Be(PortableSettingsPath);

        // Reset creates portable settings.json
        var resetResult = KeybindingsResetter.Reset(env);
        resetResult.Succeeded.Should().BeTrue(resetResult.Error);
        resetResult.SettingsPath.Should().Be(PortableSettingsPath);
        File.Exists(PortableSettingsPath).Should().BeTrue();

        // Startup loads portable settings.json
        var loaded = SettingsLoader.LoadWithConfigDirectory(env);
        loaded.ConfigDirectory.Should().Be(_appDir);
        loaded.Settings.Warning.Should().BeNull();
        loaded.Settings.ShowKeyHints.Should().BeTrue();

        // Unselected locations are byte-for-byte unchanged
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(overrideOriginal);
        File.ReadAllBytes(ProfileSettingsPath).Should().Equal(profileOriginal);
    }

    [Fact]
    public void Portable_ExistingLegacyInsertSettingIsPreservedWhileRetreatInheritsShiftUp()
    {
        File.WriteAllText(Path.Combine(_appDir, "portable"), "");
        const string legacyJson = """
            {
              "schemaVersion": 1,
              "keybindings": {
                "toggleMarkAndAdvance": "Insert"
              },
              "ui": { "showKeyHints": false }
            }
            """;
        File.WriteAllText(PortableSettingsPath, legacyJson);
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);

        var loaded = SettingsLoader.LoadWithConfigDirectory(env).Settings;
        loaded.Warning.Should().BeNull();
        loaded.ShowKeyHints.Should().BeFalse();
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMarkAndAdvance)!.Value.Format().Should().Be("Ins");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMarkAndRetreat)!.Value.Format().Should().Be("Shift+Up");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CopyFiles)!.Value.Format().Should().Be("Ctrl+C");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CutFiles)!.Value.Format().Should().Be("Ctrl+X");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.PasteFiles)!.Value.Format().Should().Be("Ctrl+V");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CollapseAll)!.Value.Format().Should().Be("Shift+Left");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.OpenInRightPane)!.Value.Format().Should().Be("Ctrl+Right");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.OpenInLeftPane)!.Value.Format().Should().Be("Ctrl+Left");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.HistoryBack)!.Value.Format().Should().Be("Alt+[");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.HistoryForward)!.Value.Format().Should().Be("Alt+]");
        File.ReadAllText(PortableSettingsPath).Should().Be(legacyJson);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Matrix_WithoutMarkerAndEmptyOverrideUsesProfileAndLeavesOtherDirsAbsent(string? overrideValue)
    {
        var env = SettingsPathEnvironment.ForTest(_appDir, overrideValue, _appDataDir);

        SettingsPathResolver.TryResolve(env, out var resolved, out var err).Should().BeTrue(err);
        resolved.Should().Be(ProfileSettingsPath);

        var reset = KeybindingsResetter.Reset(env);
        reset.Succeeded.Should().BeTrue(reset.Error);
        reset.SettingsPath.Should().Be(ProfileSettingsPath);
        File.Exists(ProfileSettingsPath).Should().BeTrue();
        File.Exists(PortableSettingsPath).Should().BeFalse();
        File.Exists(OverrideSettingsPath).Should().BeFalse();

        var loaded = SettingsLoader.LoadWithConfigDirectory(env);
        loaded.ConfigDirectory.Should().Be(Path.GetDirectoryName(ProfileSettingsPath));
        loaded.Settings.Warning.Should().BeNull();
    }

    [Fact]
    public void Matrix_WithoutMarkerAndValidOverrideUsesOnlyOverride()
    {
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);

        SettingsPathResolver.TryResolve(env, out var resolved, out var err).Should().BeTrue(err);
        resolved.Should().Be(OverrideSettingsPath);

        var reset = KeybindingsResetter.Reset(env);
        reset.Succeeded.Should().BeTrue(reset.Error);
        reset.SettingsPath.Should().Be(OverrideSettingsPath);
        File.Exists(OverrideSettingsPath).Should().BeTrue();

        File.WriteAllText(OverrideSettingsPath, "{ broken settings");
        var loaded = SettingsLoader.LoadWithConfigDirectory(env);
        loaded.Settings.Warning.Should().NotBeNull();
        loaded.ConfigDirectory.Should().Be(_overrideDir);
        File.Exists(PortableSettingsPath).Should().BeFalse();
        File.Exists(ProfileSettingsPath).Should().BeFalse();
    }

    [Theory]
    [InlineData("relative\\dir")]
    [InlineData("   ")]
    [InlineData("C:relative")]
    public void Matrix_WithoutMarkerAndInvalidOverrideFailsWithoutFallingBackToProfile(string badOverride)
    {
        var env = SettingsPathEnvironment.ForTest(_appDir, badOverride, _appDataDir);

        SettingsPathResolver.TryResolve(env, out _, out var err).Should().BeFalse();
        err.Should().Contain(SettingsPathResolver.ConfigDirEnvironmentVariable);

        var reset = KeybindingsResetter.Reset(env);
        reset.Succeeded.Should().BeFalse();
        reset.Error.Should().Contain(SettingsPathResolver.ConfigDirEnvironmentVariable);

        var loaded = SettingsLoader.LoadWithConfigDirectory(env);
        loaded.ConfigDirectory.Should().BeNull();
        loaded.Settings.Warning.Should().NotBeNull();
        loaded.Settings.Warning!.UsedDefaults.Should().BeTrue();

        File.Exists(ProfileSettingsPath).Should().BeFalse();
        File.Exists(PortableSettingsPath).Should().BeFalse();
    }

    [Fact]
    public void Matrix_MissingAppDataWithoutMarkerOrOverrideFailsCleanly()
    {
        var env = SettingsPathEnvironment.ForTest(_appDir, null, "");

        var reset = KeybindingsResetter.Reset(env);
        reset.Succeeded.Should().BeFalse();
        reset.Error.Should().Contain("application data");

        var loaded = SettingsLoader.LoadWithConfigDirectory(env).Settings;
        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.UsedDefaults.Should().BeTrue();
        File.Exists(PortableSettingsPath).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("VALID_OVERRIDE")]
    [InlineData("relative\\dir")]
    public void Matrix_MarkerDetectionFailureBlocksBothStartupAndResetWithoutFallback(string? overrideToken)
    {
        var overrideValue = overrideToken == "VALID_OVERRIDE" ? _overrideDir : overrideToken;
        var env = SettingsPathEnvironment.ForTest(
            _appDir,
            overrideValue,
            _appDataDir,
            _ => new PortableMarkerCheckResult(PortableMarkerStatus.Error, "Access denied while checking portable mode marker."));

        var reset = KeybindingsResetter.Reset(env);
        reset.Succeeded.Should().BeFalse();
        reset.Error.Should().Contain("portable");

        var loaded = SettingsLoader.LoadWithConfigDirectory(env).Settings;
        loaded.Warning.Should().NotBeNull();
        loaded.Warning!.UsedDefaults.Should().BeTrue();
        loaded.Warning.Reason.Should().Contain("portable");

        File.Exists(PortableSettingsPath).Should().BeFalse();
        File.Exists(OverrideSettingsPath).Should().BeFalse();
        File.Exists(ProfileSettingsPath).Should().BeFalse();
    }

    [Fact]
    public void Reset_PreservesCommentsUnknownFieldsNestedKeybindingsUiAndColorsAndIsIdempotent()
    {
        Directory.CreateDirectory(_overrideDir);
        const string initial = """
            {
              // Keep this header comment
              "schemaVersion": 1,
              "customSection": {
                "keybindings": { "keepMe": "yes" }
              },
              /* Comment before keybindings */
              "keybindings": {
                "showKeybindings": null,
                "copy": "NOT_A_KEY",
                "quit": null,
                "newFile": "Alt+N",
                "toggleMarkAndAdvance": "Insert"
              },
              "ui": {
                "showKeyHints": false,
              },
              "colors": {
                "directory": "#80C8FF",
              },
            }
            """;
        File.WriteAllText(OverrideSettingsPath, initial, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);

        var firstReset = KeybindingsResetter.Reset(env);
        firstReset.Succeeded.Should().BeTrue(firstReset.Error);
        firstReset.SettingsPath.Should().Be(OverrideSettingsPath);

        var afterFirstBytes = File.ReadAllBytes(OverrideSettingsPath);
        afterFirstBytes[..3].Should().Equal(0xEF, 0xBB, 0xBF); // UTF-8 BOM preserved
        var afterFirstText = File.ReadAllText(OverrideSettingsPath);
        afterFirstText.Should().Contain("// Keep this header comment");
        afterFirstText.Should().Contain("/* Comment before keybindings */");
        afterFirstText.Should().Contain("\"keepMe\": \"yes\"");
        afterFirstText.Should().Contain("\"showKeyHints\": false");
        afterFirstText.Should().Contain("\"directory\": \"#80C8FF\"");

        // Compare ENTIRE keybindings section structurally with embedded resource
        var docOptions = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using var updatedDoc = JsonDocument.Parse(afterFirstText, docOptions);
        using var embeddedDoc = JsonDocument.Parse(EmbeddedSettingsResource.ReadText(), docOptions);
        JsonElement.DeepEquals(
            updatedDoc.RootElement.GetProperty("keybindings"),
            embeddedDoc.RootElement.GetProperty("keybindings")).Should().BeTrue();

        // Repeated reset produces exact same bytes
        var secondReset = KeybindingsResetter.Reset(env);
        secondReset.Succeeded.Should().BeTrue(secondReset.Error);
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(afterFirstBytes);

        // Next interactive load succeeds cleanly with revised defaults, F1, hidden hints, custom color, and warning only for unknown top-level prop
        var loaded = SettingsLoader.LoadWithConfigDirectory(env).Settings;
        loaded.ShowKeyHints.Should().BeFalse();
        loaded.Colors.Directory.Should().Be(new Paelyx.Twyx.Terminal.Settings.RgbColor(0x80, 0xC8, 0xFF));
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ShowKeybindings)!.Value.Format().Should().Be("F1");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByName)!.Value.Format().Should().Be("Alt+N");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByType)!.Value.Format().Should().Be("Alt+T");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortByDate)!.Value.Format().Should().Be("Alt+D");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.SortBySize)!.Value.Format().Should().Be("Alt+S");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.PinTab)!.Value.Format().Should().Be("Alt+P");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.PreviousTab)!.Value.Format().Should().Be("Ctrl+Alt+Left");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NextTab)!.Value.Format().Should().Be("Ctrl+Alt+Right");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.GoToTabHome)!.Value.Format().Should().Be("Alt+Home");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CloseTab)!.Value.Format().Should().Be("Alt+W");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMarkAndAdvance)!.Value.Format().Should().Be("Shift+Down");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ToggleMarkAndRetreat)!.Value.Format().Should().Be("Shift+Up");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CopyFiles)!.Value.Format().Should().Be("Ctrl+C");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CutFiles)!.Value.Format().Should().Be("Ctrl+X");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.PasteFiles)!.Value.Format().Should().Be("Ctrl+V");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CollapseAll)!.Value.Format().Should().Be("Shift+Left");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.OpenInRightPane)!.Value.Format().Should().Be("Ctrl+Right");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.OpenInLeftPane)!.Value.Format().Should().Be("Ctrl+Left");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.HistoryBack)!.Value.Format().Should().Be("Alt+[");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.HistoryForward)!.Value.Format().Should().Be("Alt+]");
        loaded.KeyBindings.TryGetAction(InputContext.Pane, new KeyGesture(global::Terminal.Gui.Drivers.KeyCode.Insert), out _).Should().BeFalse();
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.NewFile)!.Value.Format().Should().Be("Ctrl+N");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Copy)!.Value.Format().Should().Be("F5");
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Quit)!.Value.Format().Should().Be("Ctrl+Q");
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "ui": { "showKeyHints": false } }""")]
    [InlineData("""{ "schemaVersion": 1, "ui": { "showKeyHints": false }, }""")]
    [InlineData("{\"schemaVersion\":1 // note\r,}")]
    [InlineData("{\"schemaVersion\":1 // note\n,}")]
    [InlineData("{\"schemaVersion\":1 // note\r\n,}")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": "totally broken" }""")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": null }""")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": [1, 2, 3] }""")]
    public void Reset_RecoversFromMissingOrArbitraryKeybindingsSection(string json)
    {
        Directory.CreateDirectory(_overrideDir);
        File.WriteAllText(OverrideSettingsPath, json);
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);

        var reset = KeybindingsResetter.Reset(env);
        reset.Succeeded.Should().BeTrue(reset.Error);

        var loaded = SettingsLoader.LoadWithConfigDirectory(env).Settings;
        loaded.Warning.Should().BeNull();
        loaded.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.ShowKeybindings)!.Value.Format().Should().Be("F1");
    }

    [Theory]
    [InlineData("{ broken json")]
    [InlineData("""{ "schemaVersion": 2, "keybindings": {} }""")]
    [InlineData("""{ "keybindings": {} }""")]
    [InlineData("""{ "schemaVersion": "1", "keybindings": {} }""")]
    [InlineData("""{ "schemaVersion": 1, "keybindings": {}, "keybindings": {} }""")]
    [InlineData("""[]""")]
    public void Reset_RejectsCorruptOrUnsupportedFileAndPreservesOriginalBytes(string invalidJson)
    {
        Directory.CreateDirectory(_overrideDir);
        var originalBytes = Encoding.UTF8.GetBytes(invalidJson);
        File.WriteAllBytes(OverrideSettingsPath, originalBytes);
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);

        var reset = KeybindingsResetter.Reset(env);
        reset.Succeeded.Should().BeFalse();
        reset.Error.Should().NotBeNullOrWhiteSpace();
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(originalBytes);
        Directory.GetFiles(_overrideDir).Should().Equal(OverrideSettingsPath);
    }

    [Fact]
    public void Reset_FailureDuringReadCreateConcurrentRaceOrReplacePreservesFileAndCleansUpTemp()
    {
        Directory.CreateDirectory(_overrideDir);
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);

        // 1. Read access denied
        var readDeniedStore = new SettingsFileStore(readAllBytes: _ => throw new UnauthorizedAccessException());
        var readFail = KeybindingsResetter.Reset(env, readDeniedStore);
        readFail.Succeeded.Should().BeFalse();
        readFail.Error.Should().Contain("Access denied");

        // 2. Concurrent creation race when file did not exist initially
        var concurrentBytes = """{ "schemaVersion": 1, "ui": { "showKeyHints": false } }"""u8.ToArray();
        var raceStore = new SettingsFileStore(
            moveNewFile: (_, dst) =>
            {
                File.WriteAllBytes(dst, concurrentBytes);
                throw new IOException("Already exists");
            });
        var raceResult = KeybindingsResetter.Reset(env, raceStore);
        raceResult.Succeeded.Should().BeFalse();
        raceResult.Error.Should().Contain("concurrently");
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(concurrentBytes);
        Directory.GetFiles(_overrideDir).Should().Equal(OverrideSettingsPath);

        // 3. Atomic replace failure on existing file leaves original intact and removes temp file
        var replaceFailStore = new SettingsFileStore(
            replaceExistingFile: (_, _, _) => throw new IOException("Simulated replace failure"));
        var replaceResult = KeybindingsResetter.Reset(env, replaceFailStore);
        replaceResult.Succeeded.Should().BeFalse();
        replaceResult.Stage.Should().Be("write settings file");
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(concurrentBytes);
        Directory.GetFiles(_overrideDir).Should().Equal(OverrideSettingsPath);
    }

    [Fact]
    public void Reset_AbortsWhenExistingFileIsModifiedReplacedOrDeletedBetweenReadAndPublish()
    {
        Directory.CreateDirectory(_overrideDir);
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);

        var v1Bytes = """{ "schemaVersion": 1, "extra": 1, "keybindings": { "copy": "F9" } }"""u8.ToArray();
        var v2Bytes = """{ "schemaVersion": 1, "extra": 2, "keybindings": { "copy": "F9" } }"""u8.ToArray();

        // 1. Existing file modified during readAllBytes before snapshot returns
        File.WriteAllBytes(OverrideSettingsPath, v1Bytes);
        var mutateOnReadStore = new SettingsFileStore(
            readAllBytes: path =>
            {
                var snapshot = File.ReadAllBytes(path);
                File.WriteAllBytes(path, v2Bytes);
                return snapshot;
            });
        var mutateOnReadResult = KeybindingsResetter.Reset(env, mutateOnReadStore);
        mutateOnReadResult.Succeeded.Should().BeFalse();
        mutateOnReadResult.Error.Should().Contain("modified concurrently");
        mutateOnReadResult.Remediation.Should().Contain("--reset-keybindings");
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(v2Bytes);
        Directory.GetFiles(_overrideDir).Should().Equal(OverrideSettingsPath);

        // 2. Existing file modified in-place between lock release and publish
        File.WriteAllBytes(OverrideSettingsPath, v1Bytes);
        var mutateBeforeReplaceStore = new SettingsFileStore(
            beforeReplace: path => File.WriteAllBytes(path, v2Bytes));
        var mutateBeforeReplaceResult = KeybindingsResetter.Reset(env, mutateBeforeReplaceStore);
        mutateBeforeReplaceResult.Succeeded.Should().BeFalse();
        mutateBeforeReplaceResult.Error.Should().Contain("modified concurrently");
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(v2Bytes);
        Directory.GetFiles(_overrideDir).Should().Equal(OverrideSettingsPath);

        // 3. Existing file atomically replaced by an editor (temp file + overwrite move) before publish
        File.WriteAllBytes(OverrideSettingsPath, v1Bytes);
        var atomicReplaceStore = new SettingsFileStore(
            beforeReplace: path =>
            {
                var editorTemp = Path.Combine(_overrideDir, "editor.tmp");
                File.WriteAllBytes(editorTemp, v2Bytes);
                File.Move(editorTemp, path, overwrite: true);
            });
        var atomicReplaceResult = KeybindingsResetter.Reset(env, atomicReplaceStore);
        atomicReplaceResult.Succeeded.Should().BeFalse();
        atomicReplaceResult.Error.Should().Contain("concurrently");
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(v2Bytes);
        Directory.GetFiles(_overrideDir).Should().Equal(OverrideSettingsPath);

        // 4. Existing file deleted before publish
        File.WriteAllBytes(OverrideSettingsPath, v1Bytes);
        var deleteBeforeReplaceStore = new SettingsFileStore(
            beforeReplace: File.Delete);
        var deleteResult = KeybindingsResetter.Reset(env, deleteBeforeReplaceStore);
        deleteResult.Succeeded.Should().BeFalse();
        deleteResult.Error.Should().Contain("removed");
        File.Exists(OverrideSettingsPath).Should().BeFalse();
        Directory.GetFiles(_overrideDir).Should().BeEmpty();
    }

    [Fact]
    public void Reset_DetectsAndPreservesConcurrentEditorSaveOrDeleteAfterVerificationBeforeFileReplace()
    {
        Directory.CreateDirectory(_overrideDir);
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);

        var v1Bytes = """{ "schemaVersion": 1, "extra": 1, "keybindings": { "copy": "F9" } }"""u8.ToArray();
        var v2Bytes = """{ "schemaVersion": 1, "extra": 2, "keybindings": { "copy": "F9" } }"""u8.ToArray();
        var v3Bytes = """{ "schemaVersion": 1, "extra": 3, "keybindings": { "copy": "F9" } }"""u8.ToArray();

        // 1. Editor atomically saves extra: 2 AFTER VerifyTargetUnchanged exits, immediately before File.Replace
        File.WriteAllBytes(OverrideSettingsPath, v1Bytes);
        var firstReplace = true;
        var postVerifyEditorRaceStore = new SettingsFileStore(
            replaceExistingFile: (src, dst, backup) =>
            {
                if (firstReplace)
                {
                    firstReplace = false;
                    var editorTemp = Path.Combine(_overrideDir, "editor-post-verify.tmp");
                    File.WriteAllBytes(editorTemp, v2Bytes);
                    File.Move(editorTemp, dst, overwrite: true);
                }

                File.Replace(src, dst, backup, ignoreMetadataErrors: true);
            });
        var postVerifyResult = KeybindingsResetter.Reset(env, postVerifyEditorRaceStore);
        postVerifyResult.Succeeded.Should().BeFalse();
        postVerifyResult.Error.Should().Contain("modified concurrently");
        postVerifyResult.Remediation.Should().Contain("--reset-keybindings");
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(v2Bytes);
        Directory.GetFiles(_overrideDir).Should().Equal(OverrideSettingsPath);

        // 2. Double race: editor saves extra: 2 before File.Replace AND extra: 3 before rollback
        //    Reset must NOT overwrite extra: 3 and must preserve extra: 2 in the reported backup file.
        File.WriteAllBytes(OverrideSettingsPath, v1Bytes);
        var doubleRaceFirst = true;
        var doubleRaceStore = new SettingsFileStore(
            replaceExistingFile: (src, dst, backup) =>
            {
                if (doubleRaceFirst)
                {
                    doubleRaceFirst = false;
                    var editorTemp = Path.Combine(_overrideDir, "editor-v2.tmp");
                    File.WriteAllBytes(editorTemp, v2Bytes);
                    File.Move(editorTemp, dst, overwrite: true);
                }

                File.Replace(src, dst, backup, ignoreMetadataErrors: true);
            },
            beforeRollback: path => File.WriteAllBytes(path, v3Bytes));
        var doubleRaceResult = KeybindingsResetter.Reset(env, doubleRaceStore);
        doubleRaceResult.Succeeded.Should().BeFalse();
        doubleRaceResult.Error.Should().Contain("preserved at");
        File.ReadAllBytes(OverrideSettingsPath).Should().Equal(v3Bytes);
        var backupFiles = Directory.GetFiles(_overrideDir, "settings.json.*.bak");
        backupFiles.Should().ContainSingle();
        doubleRaceResult.Error.Should().Contain(backupFiles[0]);
        File.ReadAllBytes(backupFiles[0]).Should().Equal(v2Bytes);
        File.Delete(backupFiles[0]);

        // 3. Editor deletes settings.json AFTER VerifyTargetUnchanged exits, immediately before File.Replace
        File.WriteAllBytes(OverrideSettingsPath, v1Bytes);
        var postVerifyDeleteStore = new SettingsFileStore(
            replaceExistingFile: (src, dst, backup) =>
            {
                File.Delete(dst);
                File.Replace(src, dst, backup, ignoreMetadataErrors: true);
            });
        var postVerifyDeleteResult = KeybindingsResetter.Reset(env, postVerifyDeleteStore);
        postVerifyDeleteResult.Succeeded.Should().BeFalse();
        postVerifyDeleteResult.Error.Should().Contain("removed");
        File.Exists(OverrideSettingsPath).Should().BeFalse();
        Directory.GetFiles(_overrideDir).Should().BeEmpty();
    }

    [Fact]
    public void Reset_HoldsExclusiveFileLockWhileStagingTempFileBlockingInPlaceAndAtomicEdits()
    {
        Directory.CreateDirectory(_overrideDir);
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);
        File.WriteAllText(OverrideSettingsPath, """{ "schemaVersion": 1, "keybindings": { "copy": "F9" } }""");

        var inPlaceBlocked = false;
        var deleteBlocked = false;
        var atomicMoveBlocked = false;

        var probeLockStore = new SettingsFileStore(
            writeTempFile: (tempPath, content) =>
            {
                try
                {
                    File.WriteAllText(OverrideSettingsPath, """{ "schemaVersion": 1, "extra": 2 }""");
                }
                catch (IOException)
                {
                    inPlaceBlocked = true;
                }

                try
                {
                    File.Delete(OverrideSettingsPath);
                }
                catch (IOException)
                {
                    deleteBlocked = true;
                }

                var other = Path.Combine(_overrideDir, "editor-save.tmp");
                File.WriteAllText(other, """{ "schemaVersion": 1, "extra": 3 }""");
                try
                {
                    File.Move(other, OverrideSettingsPath, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    atomicMoveBlocked = true;
                }
                finally
                {
                    if (File.Exists(other))
                        File.Delete(other);
                }

                File.WriteAllBytes(tempPath, content);
            });

        var result = KeybindingsResetter.Reset(env, probeLockStore);
        result.Succeeded.Should().BeTrue(result.Error);
        inPlaceBlocked.Should().BeTrue();
        deleteBlocked.Should().BeTrue();
        atomicMoveBlocked.Should().BeTrue();
    }

    [Fact]
    public void HostCli_VersionSkipsMarkerDetectionAndInteractiveStartup()
    {
        var env = SettingsPathEnvironment.ForTest(_appDir, null, null, _ => throw new InvalidOperationException("Marker accessed"));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var result = HostCli.Run(["--version"], stdout, stderr, () => throw new InvalidOperationException("TUI started"), env);

        result.Should().Be(0);
        stderr.ToString().Should().BeEmpty();
        stdout.ToString().Should().MatchRegex(@"\Atwyx \d+\.\d+\.\d+(-[a-z]+\.\d+)?\r?\n\z");
    }

    [Fact]
    public void HostCli_HandlesHelpResetAndInvalidArgsWithoutLaunchingInteractiveTui()
    {
        var env = SettingsPathEnvironment.ForTest(_appDir, _overrideDir, _appDataDir);
        var interactiveCalls = 0;
        int RunInteractive() => ++interactiveCalls;

        // --help prints help, exits 0, does not touch files or TUI
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var code = HostCli.Run(["--help"], stdout, stderr, RunInteractive, env);
            code.Should().Be(0);
            stdout.ToString().Should().ContainAll(
                "--reset-keybindings",
                "F1",
                "portable",
                "single shortcut string",
                "non-empty array",
                "null",
                "inherit",
                "\"copy\": null",
                "explicit user binding",
                "two explicit bindings");
            stderr.ToString().Should().BeEmpty();
            interactiveCalls.Should().Be(0);
            File.Exists(OverrideSettingsPath).Should().BeFalse();
        }

        // Invalid args exit 2, write stderr, do not touch files or TUI
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var code = HostCli.Run(["--reset-keybindings", "--unexpected"], stdout, stderr, RunInteractive, env);
            code.Should().Be(2);
            stdout.ToString().Should().BeEmpty();
            stderr.ToString().Should().Contain("Invalid arguments").And.Contain("--help");
            interactiveCalls.Should().Be(0);
            File.Exists(OverrideSettingsPath).Should().BeFalse();
        }

        // --reset-keybindings prints absolute path to stdout, exits 0, does not launch TUI
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var code = HostCli.Run(["--reset-keybindings"], stdout, stderr, RunInteractive, env);
            code.Should().Be(0);
            stdout.ToString().Trim().Should().Be(OverrideSettingsPath);
            stderr.ToString().Should().BeEmpty();
            interactiveCalls.Should().Be(0);
            File.Exists(OverrideSettingsPath).Should().BeTrue();
        }

        // --reset-keybindings error writes actionable English diagnostics to stderr and exits non-zero
        File.WriteAllText(OverrideSettingsPath, "{ invalid");
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var code = HostCli.Run(["--reset-keybindings"], stdout, stderr, RunInteractive, env);
            code.Should().NotBe(0);
            stdout.ToString().Should().BeEmpty();
            stderr.ToString().Should().Contain("Error:").And.Contain(OverrideSettingsPath).And.Contain("How to fix:");
            interactiveCalls.Should().Be(0);
        }
    }

    public void Dispose()
    {
        if (_root.Exists)
            _root.Delete(recursive: true);
    }
}

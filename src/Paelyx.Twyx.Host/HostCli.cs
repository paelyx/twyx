using Paelyx.Twyx.Host.Settings;

namespace Paelyx.Twyx.Host;

internal static class HostCli
{
    public const string HelpFlag = "--help";
    public const string ShortHelpFlag = "-h";
    public const string ResetKeybindingsFlag = "--reset-keybindings";

    public static int Run(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<int> runInteractive,
        SettingsPathEnvironment? environment = null,
        SettingsFileStore? fileStore = null)
    {
        if (args.Length == 0)
            return runInteractive();

        if (args.Length == 1 && args[0] is HelpFlag or ShortHelpFlag)
        {
            stdout.WriteLine(FormatHelpText());
            return 0;
        }

        if (args.Length == 1 && args[0] == ResetKeybindingsFlag)
        {
            var result = KeybindingsResetter.Reset(environment, fileStore);
            if (result.Succeeded)
            {
                stdout.WriteLine(result.SettingsPath);
                return 0;
            }

            stderr.WriteLine($"Error: Failed to {result.Stage ?? "reset keybindings"}.");
            if (!string.IsNullOrEmpty(result.SettingsPath))
                stderr.WriteLine($"Path: {result.SettingsPath}");
            if (!string.IsNullOrEmpty(result.Error))
                stderr.WriteLine($"Reason: {result.Error}");
            if (!string.IsNullOrEmpty(result.Remediation))
                stderr.WriteLine($"How to fix: {result.Remediation}");
            return 1;
        }

        stderr.WriteLine($"Error: Invalid arguments: {string.Join(' ', args)}");
        stderr.WriteLine($"Run 'twyx {HelpFlag}' to see available options.");
        return 2;
    }

    internal static string FormatHelpText() =>
        """
        Twyx — dual-pane terminal file manager for Windows

        Usage:
          twyx                     Launch Twyx interactive file manager
          twyx --reset-keybindings Restore default keybindings in settings.json and exit
          twyx --help, -h          Show this help message and exit

        In-app shortcut help:
          Press F1 (configurable via keybindings.showKeybindings) to open the scrollable
          keyboard shortcut help dialog, even when ui.showKeyHints is false.

        Settings file resolution (used by both startup and --reset-keybindings):
          1. If a 'portable' file exists beside the Twyx executable, Twyx uses
             'settings.json' in that same directory and ignores TWYX_CONFIG_DIR.
          2. Otherwise, if TWYX_CONFIG_DIR is set and non-empty, it must be an absolute
             directory path and Twyx uses '<TWYX_CONFIG_DIR>\settings.json'.
          3. Otherwise, Twyx uses '%APPDATA%\Paelyx\Twyx\settings.json'.

        Keybindings recovery:
          --reset-keybindings replaces only the top-level 'keybindings' section with the
          shipped defaults (or creates settings.json if absent), preserving all other
          settings such as 'ui', 'colors', comments, and unknown properties.
        """;
}

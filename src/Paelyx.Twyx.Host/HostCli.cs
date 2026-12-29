using System.Reflection;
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

        if (args is ["--version"])
        {
            var version = typeof(HostCli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
            stdout.WriteLine($"twyx {version.Split('+', 2)[0]}");
            return 0;
        }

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
          twyx --version           Print the application version and exit
          twyx --reset-keybindings Restore default keybindings in settings.json and exit
          twyx --help, -h          Show this help message and exit

        In-app shortcut help:
          Press F1 (configurable via keybindings.showKeybindings) to open the scrollable
          keyboard shortcut help dialog, even when ui.showKeyHints is false.

        Customizing keybindings in settings.json:
          Each action under "keybindings" accepts:
            - A single shortcut string, e.g. "quit": "F10"
            - A non-empty array of shortcuts, e.g. "showKeybindings": ["F4", "Ctrl+H"]
            - null to disable the action completely, e.g. "copy": null
          Omitted actions inherit their shipped defaults. Example:
            {
              "schemaVersion": 1,
              "keybindings": {
                "showKeybindings": ["F4", "Ctrl+H"],
                "copy": null,
                "quit": "F10"
              }
            }

        Conflict rules:
          - An explicit user binding overrides a conflicting inherited default in the
            same input context (only the disputed inherited key is skipped, with a warning).
          - If two explicit bindings assign the same key in the same context, that key
            is disabled for both actions in that context (other shortcuts and contexts
            remain active), with a warning.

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

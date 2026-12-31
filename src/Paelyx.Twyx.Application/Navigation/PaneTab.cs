using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

public sealed record PaneTab
{
    private readonly string? _navigationPath;

    public PaneTab(string homePath, string label)
    {
        HomePath = homePath;
        Label = label;
        _navigationPath = PathComparison.ResolveAbsolutePath(homePath);
    }

    // Keep the original spelling in the snapshot. Parent navigation needs the resolved segments.
    public string HomePath { get; }
    public string Label { get; }
    internal string NavigationPath => _navigationPath ?? throw new InvalidOperationException("Invalid tab home path.");

    // JSON serialization would silently replace an unpaired surrogate with U+FFFD.
    public bool IsValid() =>
        _navigationPath is not null && Utf16Text.IndexOfUnpairedSurrogate(HomePath) < 0 &&
        !string.IsNullOrWhiteSpace(Label) && Utf16Text.IndexOfUnpairedSurrogate(Label) < 0 &&
        !Label.Any(IsInvalidLabelCharacter);

    internal static PaneTab? TryCreate(string path)
    {
        var name = FolderDisplayName.FromPath(path);
        if (name.Any(IsInvalidLabelCharacter))
        {
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
                if (IsInvalidLabelCharacter(chars[i]))
                    chars[i] = ' ';
            name = new string(chars);
        }

        var tab = new PaneTab(path, string.IsNullOrWhiteSpace(name) ? "Folder" : name);
        return tab.IsValid() ? tab : null;
    }

    private static bool IsInvalidLabelCharacter(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';
}

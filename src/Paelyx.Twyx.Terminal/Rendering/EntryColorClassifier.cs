using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class EntryColorClassifier
{
    public static EntryColorCategory GetCategory(DirectoryEntry entry)
    {
        if (entry.IsDirectory)
            return EntryColorCategory.Directory;

        if (entry.Name.Equals(".editorconfig", StringComparison.OrdinalIgnoreCase) ||
            entry.Name.Equals(".gitignore", StringComparison.OrdinalIgnoreCase))
        {
            return EntryColorCategory.Configuration;
        }

        var extension = EntryExtension.GetSpan(entry.Name, isDirectory: false);
        return extension.Length switch
        {
            2 => ClassifyLength2(extension),
            3 => ClassifyLength3(extension),
            4 => ClassifyLength4(extension),
            6 => extension.Equals("csproj", StringComparison.OrdinalIgnoreCase)
                ? EntryColorCategory.Source
                : EntryColorCategory.Default,
            _ => EntryColorCategory.Default
        };
    }

    public static bool IsHiddenName(DirectoryEntry entry) =>
        entry.IsHidden || entry.Name.StartsWith('.');

    private static EntryColorCategory ClassifyLength2(ReadOnlySpan<char> extension)
    {
        if (extension.Equals("cs", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Source;
        if (extension.Equals("7z", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Archive;
        return EntryColorCategory.Default;
    }

    private static EntryColorCategory ClassifyLength3(ReadOnlySpan<char> extension)
    {
        if (extension.Equals("sln", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Source;
        if (extension.Equals("yml", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Configuration;
        if (extension.Equals("exe", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals("ps1", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals("cmd", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals("bat", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Executable;
        if (extension.Equals("zip", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals("rar", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Archive;
        if (extension.Equals("png", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals("jpg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals("mp3", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals("mp4", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Media;
        return EntryColorCategory.Default;
    }

    private static EntryColorCategory ClassifyLength4(ReadOnlySpan<char> extension)
    {
        if (extension.Equals("slnx", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Source;
        if (extension.Equals("json", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals("yaml", StringComparison.OrdinalIgnoreCase))
            return EntryColorCategory.Configuration;
        return EntryColorCategory.Default;
    }
}

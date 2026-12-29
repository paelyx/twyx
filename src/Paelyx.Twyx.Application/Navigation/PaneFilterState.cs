using System.Globalization;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneFilterState
{
    public string Query { get; private set; } = "";
    public bool IsActive => Query.Length > 0;
    public SavedOrigin Origin { get; private set; }

    public readonly record struct SavedOrigin(
        bool HasValue,
        bool ParentSelected,
        string? FullPath,
        bool IsDirectory,
        int? FallbackIndex,
        int Top);

    public bool AppendText(string text, bool parentSelected, string? fullPath, bool isDirectory, int? cursorTreeRow, int top)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        if (!IsActive)
            Origin = new SavedOrigin(HasValue: true, parentSelected, fullPath, isDirectory, cursorTreeRow, top);

        Query += text;
        return true;
    }

    public bool DeleteLastGrapheme(out SavedOrigin? clearedOrigin)
    {
        clearedOrigin = null;
        if (!IsActive)
            return false;

        var next = RemoveLastGrapheme(Query);
        if (next.Length == 0)
        {
            clearedOrigin = Clear();
            return true;
        }

        Query = next;
        return true;
    }

    public SavedOrigin Clear()
    {
        var origin = Origin;
        Query = "";
        Origin = default;
        return origin;
    }

    public void RewritePaths(PathRewriteIndex index)
    {
        if (!Origin.HasValue || Origin.FullPath is not { Length: > 0 } fullPath)
            return;

        if (index.TryRewrite(fullPath, out var rewritten))
            Origin = Origin with { FullPath = rewritten };
    }

    internal static string RemoveLastGrapheme(string text)
    {
        if (text.Length == 0)
            return "";

        var indices = StringInfo.ParseCombiningCharacters(text);
        return indices.Length <= 1 ? "" : text[..indices[^1]];
    }
}

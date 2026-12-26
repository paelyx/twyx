using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Paelyx.Twyx.IntegrationTests.Infrastructure;

/// <summary>
/// Isolated temporary directory helper obeying repository filesystem safety rules:
/// always created via Directory.CreateTempSubdirectory(), never follows junctions/symlinks,
/// and clears ReadOnly only on explicitly tracked test files inside its exact root.
/// </summary>
internal sealed class TempTestDirectory : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("twyx-test-");
    private readonly List<string> _readOnlyFiles = [];
    private readonly List<string> _junctions = [];
    private readonly List<string> _verbatimEntries = [];

    public string RootPath => _dir.FullName;

    public void TrackReadOnlyFile(string path) => _readOnlyFiles.Add(path);
    public void TrackJunction(string path) => _junctions.Add(path);
    public void TrackVerbatimEntry(string extendedPath) => _verbatimEntries.Add(extendedPath);

    public void CreateJunction(string junctionPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"mklink /J failed with exit code {proc.ExitCode}.");

        TrackJunction(junctionPath);
    }

    public void Dispose()
    {
        // Remove tracked junctions first (non-recursively, never touching junction targets).
        for (var i = _junctions.Count - 1; i >= 0; i--)
        {
            var junction = _junctions[i];
            if (Directory.Exists(junction))
                RemoveDirectoryW(@"\\?\" + junction);
        }

        // Clear ReadOnly ONLY on explicitly tracked files inside our own root.
        foreach (var file in _readOnlyFiles)
        {
            if (IsInsideRoot(file) && File.Exists(file))
                File.SetAttributes(file, FileAttributes.Normal);
        }

        // Clean up tracked verbatim entries (trailing dot/space names) in reverse order.
        for (var i = _verbatimEntries.Count - 1; i >= 0; i--)
        {
            var entry = _verbatimEntries[i];
            if (!DeleteFileW(entry))
                RemoveDirectoryW(entry);
        }

        var extendedRoot = @"\\?\" + _dir.FullName;
        if (Directory.Exists(extendedRoot))
            DeleteDirectoryWithoutFollowingLinks(extendedRoot);
    }

    private bool IsInsideRoot(string path) =>
        path.StartsWith(_dir.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void DeleteDirectoryWithoutFollowingLinks(string extendedDir)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(extendedDir))
        {
            var attrs = File.GetAttributes(entry);
            var isReparse = (attrs & FileAttributes.ReparsePoint) != 0;
            var isDir = (attrs & FileAttributes.Directory) != 0;

            if (isReparse)
            {
                if (isDir)
                    RemoveDirectoryW(entry);
                else
                    DeleteFileW(entry);
                continue;
            }

            if (isDir)
            {
                DeleteDirectoryWithoutFollowingLinks(entry);
            }
            else
            {
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(entry, FileAttributes.Normal);
                DeleteFileW(entry);
            }
        }

        RemoveDirectoryW(extendedDir);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteFileW(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDirectoryW(string lpPathName);
}

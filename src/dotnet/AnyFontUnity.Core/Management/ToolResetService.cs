using System.IO;

namespace AnyFontUnity.Core.Management;

public sealed record ResetFolderSummary(string FolderName, int FileCount, long TotalBytes);

public sealed record ToolResetPreview(
    IReadOnlyList<ResetFolderSummary> Folders,
    int TotalFiles,
    long TotalBytes);

public sealed record ToolResetResult(
    bool Success,
    int DeletedFiles,
    int DeletedDirectories,
    long FreedBytes,
    int SkippedLockedItems,
    string? ErrorMessage = null);

/// <summary>
/// Safely wipes ONLY AnyFontUnity's portable runtime data folders
/// (<c>fonts/</c>, <c>cache/</c>, <c>profiles/</c>, <c>config/</c>, <c>logs/</c>)
/// and recreates them empty — never touching <c>core/</c>, <c>locales/</c>, executables, or source files.
/// </summary>
public static class ToolResetService
{
    public static ToolResetPreview PreviewReset(string portableRootDir)
    {
        if (string.IsNullOrWhiteSpace(portableRootDir) || !Directory.Exists(portableRootDir))
        {
            return new ToolResetPreview([], 0, 0);
        }

        string rootFull = Path.GetFullPath(portableRootDir);
        var summaries = new List<ResetFolderSummary>();
        int totalFiles = 0;
        long totalBytes = 0;

        foreach (string folderName in BuildInfo.GetExpectedWorkspaceFolders())
        {
            string? targetDir = ResolveAllowedSubfolder(rootFull, folderName);
            int fileCount = 0;
            long folderBytes = 0;

            if (targetDir is not null && Directory.Exists(targetDir))
            {
                try
                {
                    var dirInfo = new DirectoryInfo(targetDir);
                    foreach (FileInfo file in dirInfo.EnumerateFiles("*", new EnumerationOptions
                             {
                                 RecurseSubdirectories = true,
                                 IgnoreInaccessible = true,
                                 AttributesToSkip = FileAttributes.ReparsePoint
                             }))
                    {
                        fileCount++;
                        folderBytes += file.Length;
                    }
                }
                catch
                {
                    // Return best-effort counts if transient IO occurs.
                }
            }

            summaries.Add(new ResetFolderSummary(folderName, fileCount, folderBytes));
            totalFiles += fileCount;
            totalBytes += folderBytes;
        }

        return new ToolResetPreview(summaries, totalFiles, totalBytes);
    }

    public static ToolResetResult ExecuteReset(string portableRootDir)
    {
        if (string.IsNullOrWhiteSpace(portableRootDir) || !Directory.Exists(portableRootDir))
        {
            return new ToolResetResult(false, 0, 0, 0, 0, "Portable application root directory does not exist.");
        }

        string rootFull = Path.GetFullPath(portableRootDir);
        int deletedFiles = 0;
        int deletedDirs = 0;
        long freedBytes = 0;
        int skippedLocked = 0;

        try
        {
            foreach (string folderName in BuildInfo.GetExpectedWorkspaceFolders())
            {
                string? targetDir = ResolveAllowedSubfolder(rootFull, folderName);
                if (targetDir is null)
                {
                    continue;
                }

                if (Directory.Exists(targetDir))
                {
                    DeleteDirectoryContentsBestEffort(
                        targetDir,
                        ref deletedFiles,
                        ref deletedDirs,
                        ref freedBytes,
                        ref skippedLocked);
                }

                Directory.CreateDirectory(targetDir);
            }

            return new ToolResetResult(
                Success: true,
                DeletedFiles: deletedFiles,
                DeletedDirectories: deletedDirs,
                FreedBytes: freedBytes,
                SkippedLockedItems: skippedLocked);
        }
        catch (Exception ex)
        {
            return new ToolResetResult(false, deletedFiles, deletedDirs, freedBytes, skippedLocked, ex.Message);
        }
    }

    private static string? ResolveAllowedSubfolder(string rootFull, string folderName)
    {
        string normalizedRoot = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidate = Path.GetFullPath(Path.Combine(normalizedRoot, folderName));
        string expectedParent = normalizedRoot + Path.DirectorySeparatorChar;

        if (!candidate.StartsWith(expectedParent, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return candidate;
    }

    private static void DeleteDirectoryContentsBestEffort(
        string directoryPath,
        ref int deletedFiles,
        ref int deletedDirs,
        ref long freedBytes,
        ref int skippedLocked)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch
        {
            skippedLocked++;
            return;
        }

        foreach (string file in files)
        {
            try
            {
                var info = new FileInfo(file);
                long size = info.Exists ? info.Length : 0;
                FileAttributes attrs = info.Attributes;
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                }

                File.Delete(file);
                deletedFiles++;
                freedBytes += size;
            }
            catch
            {
                skippedLocked++;
            }
        }

        IEnumerable<string> subDirs;
        try
        {
            subDirs = Directory.EnumerateDirectories(directoryPath, "*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch
        {
            skippedLocked++;
            return;
        }

        foreach (string subDir in subDirs)
        {
            DeleteDirectoryContentsBestEffort(subDir, ref deletedFiles, ref deletedDirs, ref freedBytes, ref skippedLocked);
            try
            {
                if (!Directory.EnumerateFileSystemEntries(subDir).Any())
                {
                    Directory.Delete(subDir, recursive: false);
                    deletedDirs++;
                }
            }
            catch
            {
                skippedLocked++;
            }
        }
    }
}

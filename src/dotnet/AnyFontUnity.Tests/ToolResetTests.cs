using AnyFontUnity.Core.Management;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class ToolResetTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"afu_reset_tests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Ignore transient cleanup locks.
            }
        }
    }

    [Fact]
    public void ToolResetService_PreviewAndExecute_CleansOnlyRuntimeFolders_PreservesCoreLocalesAndBinaries()
    {
        Directory.CreateDirectory(_tempRoot);

        // Protected binary/core/locale files that MUST NEVER be touched by Factory Reset.
        string exeFile = Path.Combine(_tempRoot, "AnyFontUnity.exe");
        string coreDll = Path.Combine(_tempRoot, "core", "proxy", "x64", "winhttp.dll");
        string localeFile = Path.Combine(_tempRoot, "locales", "vi.json");
        Directory.CreateDirectory(Path.GetDirectoryName(coreDll)!);
        Directory.CreateDirectory(Path.GetDirectoryName(localeFile)!);
        File.WriteAllBytes(exeFile, new byte[64]);
        File.WriteAllBytes(coreDll, new byte[128]);
        File.WriteAllText(localeFile, "{\"_meta\":{\"code\":\"vi\"}}");

        // Runtime folders that MUST be wiped clean and recreated empty.
        string cfgFile = Path.Combine(_tempRoot, "config", "games.json");
        string cacheFile = Path.Combine(_tempRoot, "cache", "game123", "manifest.json");
        string profileFile = Path.Combine(_tempRoot, "profiles", "game123.json");
        string fontPackFile = Path.Combine(_tempRoot, "fonts", "packs", "latin-vn-ru", "NotoSans.ttf");
        string logFile = Path.Combine(_tempRoot, "logs", "ui_crash.log");

        foreach (string p in new[] { cfgFile, cacheFile, profileFile, fontPackFile, logFile })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, new byte[512]);
        }

        ToolResetPreview preview = ToolResetService.PreviewReset(_tempRoot);
        Assert.Equal(5, preview.Folders.Count);
        Assert.Equal(5, preview.TotalFiles);
        Assert.Equal(5 * 512, preview.TotalBytes);

        ToolResetResult result = ToolResetService.ExecuteReset(_tempRoot);
        Assert.True(result.Success);
        Assert.Equal(5, result.DeletedFiles);
        Assert.Equal(5 * 512, result.FreedBytes);
        Assert.Equal(0, result.SkippedLockedItems);

        // Verify all 5 runtime folders exist and are completely empty.
        foreach (string folder in new[] { "config", "cache", "profiles", "fonts", "logs" })
        {
            string dir = Path.Combine(_tempRoot, folder);
            Assert.True(Directory.Exists(dir));
            Assert.Empty(Directory.EnumerateFileSystemEntries(dir));
        }

        // Verify binaries, core/, and locales/ are 100% preserved.
        Assert.True(File.Exists(exeFile));
        Assert.True(File.Exists(coreDll));
        Assert.True(File.Exists(localeFile));
    }
}

using AnyFontUnity.Core;
using Xunit;

namespace AnyFontUnity.Tests;

public class BuildInfoTests
{
    [Fact]
    public void Version_And_Milestone_ArePopulated()
    {
        Assert.False(string.IsNullOrWhiteSpace(BuildInfo.Version));
        Assert.Equal("2.0.0-beta.3", BuildInfo.Version);
        Assert.Equal("M0.1", BuildInfo.Milestone);
    }

    [Fact]
    public void ExpectedCoreFiles_ContainEightUniqueMultiArchDlls()
    {
        var files = BuildInfo.GetExpectedCoreFiles();
        Assert.Equal(8, files.Count);
        Assert.Equal(8, files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, files.Count(f => f.Contains("/x64/", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(4, files.Count(f => f.Contains("/x86/", StringComparison.OrdinalIgnoreCase)));
    }
}

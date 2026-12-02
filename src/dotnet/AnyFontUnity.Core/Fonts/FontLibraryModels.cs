using AnyFontUnity.Core.Extraction;

namespace AnyFontUnity.Core.Fonts;

public enum FontSourceKind
{
    PortableStarter = 0,
    LanguagePack = 1,
    Custom = 2,
    WindowsSystem = 3
}

/// <summary>
/// Represents a selectable replacement font discovered in portable folders or Windows Fonts,
/// annotated with real OpenType <c>cmap</c> language support badges.
/// </summary>
public sealed record LibraryFontItem(
    string Id,
    string DisplayName,
    string FilePath,
    string? RelativePortablePath,
    FontSourceKind Source,
    string? PackId,
    string? StyleCategory,
    IReadOnlyList<string> SupportedLanguageCodes,
    FontCoverageReport Coverage);

using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DeskCast.Tests;

public sealed partial class XamlIntegrityTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [GeneratedRegex(@"\{DynamicResource\s+([A-Za-z0-9_]+)\}", RegexOptions.Compiled)]
    private static partial Regex DynamicResourcePattern();

    [Fact]
    public void DarkAndLightPalettes_HaveIdenticalResourceKeys()
    {
        string srcDir = FindSrcDir();
        string darkPath = Path.Combine(srcDir, "Assets", "Themes", "DarkPalette.xaml");
        string lightPath = Path.Combine(srcDir, "Assets", "Themes", "LightPalette.xaml");

        Assert.True(File.Exists(darkPath), "Не найден DarkPalette.xaml");
        Assert.True(File.Exists(lightPath), "Не найден LightPalette.xaml");

        HashSet<string> darkKeys = ExtractKeys(darkPath);
        HashSet<string> lightKeys = ExtractKeys(lightPath);

        Assert.NotEmpty(darkKeys);
        Assert.Equal(darkKeys.OrderBy(k => k), lightKeys.OrderBy(k => k));
    }

    [Fact]
    public void AllCustomDynamicResources_ExistInBothDarkAndLightPalettes()
    {
        string srcDir = FindSrcDir();
        HashSet<string> darkKeys = ExtractKeys(Path.Combine(srcDir, "Assets", "Themes", "DarkPalette.xaml"));
        HashSet<string> lightKeys = ExtractKeys(Path.Combine(srcDir, "Assets", "Themes", "LightPalette.xaml"));

        var xamlFiles = Directory.EnumerateFiles(srcDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var missing = new List<string>();
        foreach (string file in xamlFiles)
        {
            string content = File.ReadAllText(file);
            foreach (Match match in DynamicResourcePattern().Matches(content))
            {
                string key = match.Groups[1].Value;
                if (!IsDeskCastCustomResource(key))
                {
                    continue;
                }

                if (!darkKeys.Contains(key) || !lightKeys.Contains(key))
                {
                    missing.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void Views_DoNotContainForbiddenHardcodedThemeColors()
    {
        string srcDir = FindSrcDir();
        string viewsDir = Path.Combine(srcDir, "Views");
        var xamlFiles = Directory.EnumerateFiles(viewsDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var violations = new List<string>();
        foreach (string file in xamlFiles)
        {
            string content = File.ReadAllText(file);
            string fileName = Path.GetFileName(file);

            if (content.Contains("#F51B1F2A", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add($"{fileName}: #F51B1F2A");
            }

            if (content.Contains("#FFFF6B6B", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add($"{fileName}: #FFFF6B6B");
            }

            if (string.Equals(fileName, "TitleButtonWindow.xaml", StringComparison.OrdinalIgnoreCase) &&
                content.Contains("#2EFFFFFF", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add($"{fileName}: #2EFFFFFF");
            }
        }

        Assert.Empty(violations);
    }

    private static bool IsDeskCastCustomResource(string key) =>
        key.StartsWith("Minimap", StringComparison.Ordinal) ||
        key.StartsWith("QuickSwitcher", StringComparison.Ordinal) ||
        key.StartsWith("DeskCast", StringComparison.Ordinal) ||
        key.StartsWith("ColorSwatch", StringComparison.Ordinal) ||
        key.StartsWith("AccentButton", StringComparison.Ordinal);

    private static HashSet<string> ExtractKeys(string xamlPath)
    {
        XDocument doc = XDocument.Load(xamlPath);
        return doc.Root?
            .Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal) ?? [];
    }

    private static string FindSrcDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "DeskCast.sln")))
        {
            dir = Directory.GetParent(dir)?.FullName;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!, "src", "DeskCast");
    }
}

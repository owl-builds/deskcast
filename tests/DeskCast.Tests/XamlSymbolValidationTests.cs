using System.IO;
using System.Text.RegularExpressions;
using Wpf.Ui.Controls;
using Xunit;

namespace DeskCast.Tests;

public sealed partial class XamlSymbolValidationTests
{
    [GeneratedRegex(@"\{ui:SymbolIcon\s+(?:Symbol=)?([A-Za-z0-9_]+)|Symbol=""([A-Za-z0-9_]+)""", RegexOptions.Compiled)]
    private static partial Regex SymbolPattern();

    [Fact]
    public void AllXamlSymbolIcons_AreValidSymbolRegularMembers()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "DeskCast.sln")))
        {
            dir = Directory.GetParent(dir)?.FullName;
        }

        Assert.NotNull(dir);

        string srcDir = Path.Combine(dir!, "src", "DeskCast");
        var xamlFiles = Directory.EnumerateFiles(srcDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(xamlFiles);

        int checkedCount = 0;
        var invalidSymbols = new List<string>();

        foreach (string file in xamlFiles)
        {
            string content = File.ReadAllText(file);
            foreach (Match match in SymbolPattern().Matches(content))
            {
                string symbolName = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                checkedCount++;

                if (!Enum.TryParse<SymbolRegular>(symbolName, ignoreCase: false, out SymbolRegular parsed) ||
                    !Enum.IsDefined(parsed) ||
                    parsed == SymbolRegular.Empty)
                {
                    invalidSymbols.Add($"{Path.GetFileName(file)}: {symbolName}");
                }
            }
        }

        Assert.True(checkedCount > 0, "Не найдено ни одного SymbolIcon / Symbol в XAML-файлах.");
        Assert.Empty(invalidSymbols);
    }
}

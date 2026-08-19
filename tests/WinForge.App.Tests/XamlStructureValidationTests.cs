using System.IO;
using System.Text.RegularExpressions;

namespace WinForge.App.Tests;

public sealed partial class XamlStructureValidationTests
{
    [GeneratedRegex(@"(?<prop>Margin|Padding|BorderThickness|CornerRadius)=\""(?<val>[^\""]+)\""", RegexOptions.Compiled)]
    private static partial Regex XamlThicknessRegex();

    [Fact]
    public void AllAppXamlFiles_HaveValidScalarLengthsForThicknessAndCornerRadius()
    {
        // Locate the solution/src directory from test binary output
        string baseDir = AppContext.BaseDirectory;
        string? current = baseDir;
        string? appSourceDir = null;

        while (current != null)
        {
            string candidate = Path.Combine(current, "src", "WinForge.App");
            if (Directory.Exists(candidate))
            {
                appSourceDir = candidate;
                break;
            }

            current = Directory.GetParent(current)?.FullName;
        }

        Assert.True(appSourceDir != null && Directory.Exists(appSourceDir), $"Could not locate WinForge.App source directory from '{baseDir}'.");

        var xamlFiles = Directory.GetFiles(appSourceDir, "*.xaml", SearchOption.AllDirectories);
        Assert.NotEmpty(xamlFiles);

        var failures = new List<string>();

        foreach (var file in xamlFiles)
        {
            string content = File.ReadAllText(file);
            var matches = XamlThicknessRegex().Matches(content);

            foreach (Match match in matches)
            {
                string prop = match.Groups["prop"].Value;
                string val = match.Groups["val"].Value.Trim();

                // Skip markup extensions (e.g. {Binding ...}, {StaticResource ...}, {TemplateBinding ...})
                if (val.StartsWith('{') || val.EndsWith('}'))
                {
                    continue;
                }

                // Parse comma-delimited parts
                string[] parts = val.Split(',', StringSplitOptions.TrimEntries);

                // WPF Thickness & CornerRadius only accept 1, 2, or 4 components
                if (parts.Length != 1 && parts.Length != 2 && parts.Length != 4)
                {
                    string relativePath = Path.GetRelativePath(appSourceDir, file);
                    failures.Add($"File: '{relativePath}', Property: '{prop}', InvalidValue: '{val}' (contains {parts.Length} component(s); expected 1, 2, or 4).");
                }
            }
        }

        Assert.True(failures.Count == 0, "Found invalid XAML Thickness/CornerRadius attributes:\n" + string.Join("\n", failures));
    }
}

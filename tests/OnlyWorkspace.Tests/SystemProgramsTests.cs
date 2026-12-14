using System.Text.RegularExpressions;
using OnlyWorkspace.Infrastructure.Security;

namespace OnlyWorkspace.Tests;

/// <summary>
/// A bare "explorer.exe" is searched in the current folder first: a copy placed there ran instead of Windows Explorer
/// (checked on 14/12/2026 with ShellExecute and a renamed hostname.exe). The product starts it by full path only.
/// </summary>
public sealed class SystemProgramsTests
{
    [Fact]
    public void Explorer_IsTheWindowsCopy_ByFullPath()
    {
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        Assert.True(Path.IsPathRooted(SystemPrograms.Explorer));
        Assert.Equal(expected, SystemPrograms.Explorer, ignoreCase: true);
        Assert.True(File.Exists(SystemPrograms.Explorer));
    }

    [Fact]
    public void Sources_NeverStartExplorerByBareName()
    {
        var bare = new Regex(@"""explorer(\.exe)?""", RegexOptions.IgnoreCase);
        var offenders = Directory.GetFiles(Path.Combine(TestBuildPaths.RepositoryRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) &&
                           !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            // The one place that names it, next to the Windows folder.
            .Where(path => !string.Equals(Path.GetFileName(path), "SystemPrograms.cs", StringComparison.OrdinalIgnoreCase))
            .Where(path => bare.IsMatch(File.ReadAllText(path)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Empty(offenders);
    }
}

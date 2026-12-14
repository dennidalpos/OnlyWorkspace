using System;
using System.IO;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Infrastructure.Security;

/// <summary>
/// Windows programs started by full path. A bare "explorer.exe" is searched in the current folder before the Windows
/// folder, by ShellExecute and by CreateProcess alike: a copy placed there (a download folder an .msg was opened from)
/// would run instead. The setup already starts its system commands from System32 for the same reason.
/// </summary>
public static class SystemPrograms
{
    public static string Explorer => Path.Combine(WindowsDirectory(), "explorer.exe");

    private static string WindowsDirectory()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        // Never fall back to a bare name: that is the search this class exists to avoid.
        if (string.IsNullOrEmpty(windows) || !Path.IsPathRooted(windows))
            throw new InvalidOperationException(L.T("Cartella di Windows non disponibile.", "Windows folder not available."));
        return windows;
    }
}

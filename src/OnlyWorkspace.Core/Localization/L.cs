using System;
using System.Globalization;
using System.Threading;
using Microsoft.Win32;

namespace OnlyWorkspace.Core.Localization;

/// <summary>Languages of the user interface. Italian is the source language and the fallback.</summary>
public enum UiLanguage
{
    Italian,
    English
}

/// <summary>
/// Text of the user interface in the language Office shows (Windows as fallback): English when that language is
/// English, Italian otherwise. Every visible string is written as a pair, Italian first, so the Italian text stays
/// where it was and a missing translation can't exist. Text sent to models, prompts and log lines stay Italian.
/// </summary>
public static class L
{
    /// <summary>Overrides the detected language, for scripts and screenshots: "it" or "en".</summary>
    public const string EnvironmentVariable = "ONLYWORKSPACE_UI_LANGUAGE";

    private static int _override = -1;
    private static readonly Lazy<UiLanguage> _detected = new(Detect, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Language of this process: fixed at first use, unless a test or a host sets it with <see cref="Use"/>.</summary>
    public static UiLanguage Language => _override >= 0 ? (UiLanguage)_override : _detected.Value;

    public static bool English => Language == UiLanguage.English;

    /// <summary>Two-letter tag of <see cref="Language"/>, for the page's lang attribute.</summary>
    public static string Tag => English ? "en" : "it";

    /// <summary>Culture for dates and numbers shown with the text.</summary>
    public static CultureInfo Culture => English ? CultureInfo.GetCultureInfo("en-GB") : CultureInfo.GetCultureInfo("it-IT");

    /// <summary>The text in the interface language.</summary>
    public static string T(string italian, string english) => English ? english : italian;

    /// <summary>Pins the language: tests pin Italian, whatever the machine runs.</summary>
    public static void Use(UiLanguage language) => Interlocked.Exchange(ref _override, (int)language);

    /// <summary>Language for a tag such as "en-US" or "it": English only for English tags.</summary>
    public static UiLanguage FromTag(string? tag) =>
        tag != null && tag.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase) ? UiLanguage.English : UiLanguage.Italian;

    private static UiLanguage Detect()
    {
        string? forced = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(forced)) return FromTag(forced);
        string? office = OfficeUiLanguageTag();
        return FromTag(!string.IsNullOrWhiteSpace(office) ? office : CultureInfo.CurrentUICulture.Name);
    }

    /// <summary>
    /// UI language Office uses for the current user (Office 2016 and later: 16.0). UILanguageTag is the language the
    /// user picked in Office; without it Office follows Windows, which is the fallback anyway.
    /// </summary>
    private static string? OfficeUiLanguageTag()
    {
#if NET
        if (!OperatingSystem.IsWindows()) return null;
#endif
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Office\16.0\Common\LanguageResources");
            return key?.GetValue("UILanguageTag") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return null;
        }
    }
}

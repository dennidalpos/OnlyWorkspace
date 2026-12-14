using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Outlook.UI;

public static class HtmlAssets
{
    private const string MainHtmlResource = "OnlyWorkspace.Outlook.UI.TaskPane.html";
    private const string EnglishResource = "OnlyWorkspace.Outlook.UI.TaskPane.en.json";

    private static readonly Lazy<string> _mainHtml = new(LoadMainHtml);

    public static string GetMainHtml() => _mainHtml.Value;

    private static string LoadMainHtml()
    {
        using var stream = typeof(HtmlAssets).Assembly.GetManifestResourceStream(MainHtmlResource)
            ?? throw new InvalidOperationException($"Embedded resource '{MainHtmlResource}' not found.");
        using var reader = new StreamReader(stream);
        string html = reader.ReadToEnd();
        return PageContentSecurity.Apply(L.English ? PaneLanguage.Localize(html, LoadEnglish()) : html);
    }

    private static Dictionary<string, string> LoadEnglish()
    {
        using var stream = typeof(HtmlAssets).Assembly.GetManifestResourceStream(EnglishResource)
            ?? throw new InvalidOperationException($"Embedded resource '{EnglishResource}' not found.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
    }
}

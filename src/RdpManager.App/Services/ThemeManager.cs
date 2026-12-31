using System.Windows;
using Microsoft.Win32;

namespace RdpManager.App.Services;

/// <summary>在运行时切换深色 / 浅色主题：替换合并字典中的主题画刷字典，所有 DynamicResource 立即生效。</summary>
public static class ThemeManager
{
    public static string Current { get; private set; } = "System";

    public static void Apply(string? theme)
    {
        var normalized = Normalize(theme);
        var effective = normalized == "System" ? (IsSystemDark() ? "Dark" : "Light") : normalized;
        var dict = new ResourceDictionary { Source = new Uri("Themes/" + effective + ".xaml", UriKind.Relative) };
        var merged = Application.Current.Resources.MergedDictionaries;
        var idx = -1;
        for (var i = 0; i < merged.Count; i++)
        {
            var src = merged[i].Source?.OriginalString ?? "";
            if (src.Contains("Themes/", StringComparison.OrdinalIgnoreCase) && !src.Contains("Styles", StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }

        if (idx >= 0)
        {
            merged[idx] = dict;
        }
        else
        {
            merged.Insert(0, dict);
        }

        Current = effective;
    }

    public static string Normalize(string? theme) => theme switch
    {
        "Light" => "Light",
        "Dark" => "Dark",
        "System" => "System",
        _ => "System",
    };

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return (int?)key?.GetValue("AppsUseLightTheme") is 0 or null;
        }
        catch
        {
            return true;
        }
    }
}

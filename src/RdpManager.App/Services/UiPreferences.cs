using System.IO;
using System.Text.Json;
using RdpManager.Core.Storage;

namespace RdpManager.App.Services;

/// <summary>界面偏好（非机密，解锁前即可读取）：主题等。</summary>
public sealed class UiPreferences
{
    /// <summary>主题：System / Dark / Light，默认跟随系统。</summary>
    public string Theme { get; set; } = "System";

    /// <summary>用户是否在设置里手动选择过主题（旧版本没有此字段：未选择过且仍为旧默认“深色”时迁移为跟随系统）。</summary>
    public bool ThemeChosen { get; set; }

    /// <summary>界面语言：zh-CN（默认）/ zh-TW / en。</summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>左侧连接列表宽度（像素），可拖拽分隔条调整。</summary>
    public double SidebarWidth { get; set; } = 272;

    /// <summary>设置弹窗的尺寸（可拖拽右下角调整）。</summary>
    public double SettingsWidth { get; set; } = 600;
    public double SettingsHeight { get; set; } = 640;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string FilePath => Path.Combine(AppPaths.DataDir, "ui.json");

    public static UiPreferences Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var prefs = JsonSerializer.Deserialize<UiPreferences>(File.ReadAllText(FilePath), JsonOptions) ?? new UiPreferences();
                if (!prefs.ThemeChosen && string.Equals(prefs.Theme, "Dark", StringComparison.Ordinal))
                {
                    prefs.Theme = "System"; // 旧版本默认“深色”且用户从未手动选择过主题 → 迁移为跟随系统
                }

                return prefs;
            }
        }
        catch
        {
            // 偏好文件损坏时回退默认值
        }

        return new UiPreferences();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // 忽略偏好写入失败
        }
    }
}

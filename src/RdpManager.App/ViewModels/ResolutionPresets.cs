using RdpManager.App.Services;

namespace RdpManager.App.ViewModels;

/// <summary>分辨率选项（下拉框条目）。</summary>
public sealed class ResolutionOption
{
    public string Label { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }

    public override string ToString() => Label;
}

/// <summary>常用分辨率预设。</summary>
public static class ResolutionPresets
{
    public static readonly ResolutionOption[] All =
    {
        new() { Label = "1024 × 768", Width = 1024, Height = 768 },
        new() { Label = "1280 × 720", Width = 1280, Height = 720 },
        new() { Label = "1280 × 800", Width = 1280, Height = 800 },
        new() { Label = "1366 × 768", Width = 1366, Height = 768 },
        new() { Label = "1440 × 900", Width = 1440, Height = 900 },
        new() { Label = "1600 × 900", Width = 1600, Height = 900 },
        new() { Label = "1680 × 1050", Width = 1680, Height = 1050 },
        new() { Label = "1920 × 1080", Width = 1920, Height = 1080 },
        new() { Label = "1920 × 1200", Width = 1920, Height = 1200 },
        new() { Label = "2560 × 1440", Width = 2560, Height = 1440 },
        new() { Label = "3840 × 2160", Width = 3840, Height = 2160 },
    };

    public static ResolutionOption? Find(int width, int height) =>
        All.FirstOrDefault(o => o.Width == width && o.Height == height);

    /// <summary>返回匹配的预设；非预设尺寸返回带“自定义”后缀的临时选项。</summary>
    public static ResolutionOption ForSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return All[2];
        }

        return Find(width, height) ?? new ResolutionOption { Label = width + " × " + height + Loc.T("（自定义）"), Width = width, Height = height };
    }

    /// <summary>预设列表 + 当前自定义值（如有）组成的完整选项列表。</summary>
    public static List<ResolutionOption> OptionsIncluding(int width, int height)
    {
        var list = All.ToList();
        if (width > 0 && height > 0 && Find(width, height) is null)
        {
            list.Add(new ResolutionOption { Label = width + " × " + height + Loc.T("（自定义）"), Width = width, Height = height });
        }

        return list;
    }
}

using System.Windows.Media;

namespace RdpManager.App.ViewModels;

/// <summary>连接标签/头像的配色工具。</summary>
public static class Palette
{
    public static readonly string[] ConnectionColors =
    {
        "#4C8DFF", "#8B5CF6", "#EC4899", "#F59E0B", "#10B981", "#06B6D4", "#EF4444", "#94A3B8",
    };

    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static SolidColorBrush Brush(string? hex)
    {
        var key = string.IsNullOrWhiteSpace(hex) ? ConnectionColors[0] : hex.Trim();
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var existing))
            {
                return existing;
            }

            try
            {
                var color = (Color)ColorConverter.ConvertFromString(key);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                Cache[key] = brush;
                return brush;
            }
            catch
            {
                return Brush(ConnectionColors[0]);
            }
        }
    }

    public static string Normalize(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return ConnectionColors[0];
        }

        try
        {
            ColorConverter.ConvertFromString(hex.Trim());
            return hex.Trim();
        }
        catch
        {
            return ConnectionColors[0];
        }
    }
}

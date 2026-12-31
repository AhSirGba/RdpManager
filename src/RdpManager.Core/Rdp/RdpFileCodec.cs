using System.Text;
using RdpManager.Core.Models;

namespace RdpManager.Core.Rdp;

/// <summary>.rdp 导入去重结果：NewProfiles = 主机信息不重复的条目；Duplicates = 与已有连接或本次前面某个文件主机信息相同的条目。</summary>
public sealed class RdpImportDedupeResult
{
    public List<ConnectionProfile> NewProfiles { get; } = new();
    public List<ConnectionProfile> Duplicates { get; } = new();
}

/// <summary>解析 / 生成 mstsc 的 .rdp 文件内容（key:type:value 行格式）。</summary>
public static class RdpFileCodec
{
    /// <summary>判断两条连接是否指向同一台主机：主机地址不区分大小写、忽略首尾空白，端口相同。</summary>
    public static bool IsSameHostEndpoint(ConnectionProfile a, ConnectionProfile b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return string.Equals((a.Host ?? "").Trim(), (b.Host ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
               && a.Port == b.Port;
    }

    /// <summary>
    /// 把待导入条目分成“可新增”和“主机信息重复”两组：
    /// 与现有连接主机信息相同，或与本次导入中前面已接受的条目相同 → Duplicates；其余 → NewProfiles。
    /// </summary>
    public static RdpImportDedupeResult SplitHostDuplicates(IEnumerable<ConnectionProfile> incoming, IEnumerable<ConnectionProfile> existing)
    {
        var result = new RdpImportDedupeResult();
        var accepted = new List<ConnectionProfile>(existing ?? Enumerable.Empty<ConnectionProfile>());
        foreach (var p in incoming ?? Enumerable.Empty<ConnectionProfile>())
        {
            if (accepted.Any(e => IsSameHostEndpoint(e, p)))
            {
                result.Duplicates.Add(p);
                continue;
            }

            result.NewProfiles.Add(p);
            accepted.Add(p);
        }

        return result;
    }

    public static ConnectionProfile Import(string rdpContent, string? fallbackName = null)
    {
        var map = Parse(rdpContent);

        var address = Get(map, "full address") ?? Get(map, "alternate full address") ?? "";
        var (host, port) = SplitHostPort(address);
        var userName = Get(map, "username") ?? "";
        var domain = Get(map, "domain") ?? "";
        SplitUserName(ref userName, ref domain);

        return new ConnectionProfile
        {
            Host = host,
            Port = port,
            UserName = userName,
            Domain = domain,
            DisplayName = string.IsNullOrWhiteSpace(fallbackName) ? host : fallbackName.Trim(),
            RedirectClipboard = GetBool(map, "redirectclipboard", true),
            RedirectDrives = GetBool(map, "redirectdrives", false),
            RedirectPrinters = GetBool(map, "redirectprinters", false),
            RedirectSmartCards = GetBool(map, "redirectsmartcards", false),
            RedirectAudio = GetInt(map, "audiomode", 0) == 0,
            EnableAutoReconnect = GetBool(map, "autoreconnection enabled", true),
            ConnectToAdministerServer = GetInt(map, "administrative session", 0) == 1,
            AutoLogon = GetBool(map, "autologon", true),
            DesktopWidth = Math.Clamp(GetInt(map, "desktopwidth", 1280), 640, 7680),
            DesktopHeight = Math.Clamp(GetInt(map, "desktopheight", 800), 480, 4320),
        };
    }

    public static string Export(ConnectionProfile p)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"full address:s:{p.Host}:{p.Port}");
        sb.AppendLine($"username:s:{p.UserName}");
        sb.AppendLine($"domain:s:{p.Domain}");
        sb.AppendLine("prompt for credentials:i:0");
        sb.AppendLine("authentication level:i:2");
        sb.AppendLine($"autologon:i:{(p.AutoLogon ? 1 : 0)}");
        sb.AppendLine($"audiomode:i:{(p.RedirectAudio ? 0 : 2)}");
        sb.AppendLine($"redirectclipboard:i:{(p.RedirectClipboard ? 1 : 0)}");
        sb.AppendLine($"redirectprinters:i:{(p.RedirectPrinters ? 1 : 0)}");
        sb.AppendLine($"redirectsmartcards:i:{(p.RedirectSmartCards ? 1 : 0)}");
        sb.AppendLine($"redirectdrives:i:{(p.RedirectDrives ? 1 : 0)}");
        sb.AppendLine($"autoreconnection enabled:i:{(p.EnableAutoReconnect ? 1 : 0)}");
        sb.AppendLine($"administrative session:i:{(p.ConnectToAdministerServer ? 1 : 0)}");
        sb.AppendLine($"desktopwidth:i:{p.DesktopWidth}");
        sb.AppendLine($"desktopheight:i:{p.DesktopHeight}");
        sb.AppendLine("screen mode id:i:1");
        sb.AppendLine("smart sizing:i:1");
        sb.AppendLine("session bpp:i:32");
        return sb.ToString();
    }

    internal static Dictionary<string, string> Parse(string content)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(content))
        {
            return map;
        }

        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            var first = line.IndexOf(':');
            if (first <= 0)
            {
                continue;
            }

            var second = line.IndexOf(':', first + 1);
            if (second < 0)
            {
                continue;
            }

            var key = line[..first].Trim();
            var value = line[(second + 1)..].Trim();
            map[key] = value;
        }

        return map;
    }

    internal static (string Host, int Port) SplitHostPort(string address)
    {
        address = (address ?? "").Trim();
        if (address.Length == 0)
        {
            return ("", 3389);
        }

        // [IPv6]:port
        if (address.StartsWith('['))
        {
            var end = address.IndexOf(']');
            if (end > 0)
            {
                var h = address[1..end];
                if (end + 2 <= address.Length && address[end + 1] == ':' &&
                    int.TryParse(address[(end + 2)..], out var p6) && p6 is >= 1 and <= 65535)
                {
                    return (h, p6);
                }

                return (h, 3389);
            }
        }

        var idx = address.LastIndexOf(':');
        if (idx > 0 && idx < address.Length - 1 &&
            address.IndexOf(':') == idx &&
            int.TryParse(address[(idx + 1)..], out var p) && p is >= 1 and <= 65535)
        {
            return (address[..idx], p);
        }

        return (address, 3389);
    }

    private static void SplitUserName(ref string userName, ref string domain)
    {
        if (string.IsNullOrEmpty(domain) && userName.Contains((char)92))
        {
            var i = userName.IndexOf((char)92);
            domain = userName[..i];
            userName = userName[(i + 1)..];
        }
    }

    private static string? Get(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

    private static bool GetBool(Dictionary<string, string> map, string key, bool fallback) =>
        map.TryGetValue(key, out var v) && int.TryParse(v, out var i) ? i != 0 : fallback;

    private static int GetInt(Dictionary<string, string> map, string key, int fallback) =>
        map.TryGetValue(key, out var v) && int.TryParse(v, out var i) ? i : fallback;
}

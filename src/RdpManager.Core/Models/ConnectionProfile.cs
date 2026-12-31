namespace RdpManager.Core.Models;

/// <summary>一条远程桌面连接配置。密码仅在解密后的内存对象中以明文存在，随整份 Vault 一起加密落盘。</summary>
public sealed class ConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>用户自定义的显示名称（标签栏/列表显示）。为空时回退到主机名。</summary>
    public string DisplayName { get; set; } = "";

    public string Host { get; set; } = "";
    public int Port { get; set; } = 3389;
    public string UserName { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>标签颜色（十六进制，如 "#4F8CFF"），空表示默认。</summary>
    public string Color { get; set; } = "";

    /// <summary>分组/备注，可选。</summary>
    public string Group { get; set; } = "";
    public string Notes { get; set; } = "";

    // ── RDP 选项 ──
    public bool AutoLogon { get; set; } = true;
    public int DesktopWidth { get; set; } = 1280;
    public int DesktopHeight { get; set; } = 800;
    public bool RedirectClipboard { get; set; } = true;
    public bool RedirectAudio { get; set; } = true;
    public bool RedirectDrives { get; set; }
    public bool RedirectPrinters { get; set; }
    public bool RedirectSmartCards { get; set; }
    public bool EnableAutoReconnect { get; set; } = true;
    public bool ConnectToAdministerServer { get; set; }

    // ── 性能与内存（按主机单独设置，连接/重连时生效）──
    /// <summary>使用 16 位颜色深度（默认 32 位），降低帧缓冲与解码内存。</summary>
    public bool PerfColorDepth16 { get; set; }

    /// <summary>关闭位图缓存（降低内存占用，网络流量与 CPU 略增）。</summary>
    public bool PerfDisableBitmapCache { get; set; }

    /// <summary>关闭远程桌面视觉特效（壁纸、窗口拖动、菜单动画、主题）。新连接默认关闭以省资源。</summary>
    public bool PerfDisableVisualEffects { get; set; } = true;

    /// <summary>关闭外设重定向（音频、驱动器、打印机、智能卡；剪贴板保留）。</summary>
    public bool PerfDisableRedirection { get; set; }

    /// <summary>是否启用（左侧列表开关）。关闭后不可连接，已打开的会话会被断开释放以节省内存。</summary>
    public bool Enabled { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>实际显示名：自定义名称优先，其次主机，再其次占位。</summary>
    public string EffectiveName =>
        !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName.Trim()
        : !string.IsNullOrWhiteSpace(Host) ? Host.Trim()
        : "未命名连接";

    /// <summary>host:port 形式的端点描述。</summary>
    public string Endpoint => Port == 3389 ? Host : $"{Host}:{Port}";

    public ConnectionProfile Clone()
    {
        return (ConnectionProfile)MemberwiseClone();
    }

    /// <summary>校验必填项；返回 null 表示通过，否则返回错误信息。</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            return "请填写主机地址（IP 或域名）。";
        }

        if (Host.Trim().Any(char.IsWhiteSpace))
        {
            return "主机地址不能包含空白字符。";
        }

        if (Port is < 1 or > 65535)
        {
            return "端口必须在 1–65535 之间。";
        }

        if (DesktopWidth is < 640 or > 7680 || DesktopHeight is < 480 or > 4320)
        {
            return "分辨率超出支持范围（宽 640–7680，高 480–4320）。";
        }

        return null;
    }
}

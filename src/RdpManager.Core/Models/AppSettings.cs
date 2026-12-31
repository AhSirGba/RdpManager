namespace RdpManager.Core.Models;

/// <summary>应用级设置（与连接列表一起保存在加密 Vault 内）。</summary>
public sealed class AppSettings
{
    /// <summary>主题：System / Dark / Light。</summary>
    public string Theme { get; set; } = "System";

    /// <summary>无操作自动锁定（分钟），0 = 关闭。</summary>
    public int AutoLockMinutes { get; set; } = 0;

    /// <summary>新建连接的默认分辨率。</summary>
    public int DefaultDesktopWidth { get; set; } = 1280;
    public int DefaultDesktopHeight { get; set; } = 800;

    /// <summary>是否在 Vault 文件外层再叠加 Windows DPAPI（仅当前 Windows 用户可解密）。</summary>
    public bool UseDpapi { get; set; } = true;

    /// <summary>关闭已连接的会话标签时是否需要确认。</summary>
    public bool ConfirmOnCloseSession { get; set; } = true;

    /// <summary>是否在锁屏/设置等遮挡会话时暂停渲染（保留会话连接）。保留字段，当前恒为 true。</summary>
    public bool KeepSessionsAliveOnHide { get; set; } = true;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}

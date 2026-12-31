using RdpManager.Core.Models;
using RdpManager.Core.Security;

namespace RdpManager.Core.Services;

/// <summary>连接配置的增删改查封装：每次修改后立即加密落盘。</summary>
public sealed class ConnectionStore
{
    private readonly VaultSession _session;

    public ConnectionStore(VaultSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public IReadOnlyList<ConnectionProfile> Connections => _session.Data.Connections;

    public AppSettings Settings => _session.Data.Settings;

    public ConnectionProfile? Find(string id) =>
        _session.Data.Connections.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));

    public ConnectionProfile Add(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var error = profile.Validate();
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(profile));
        }

        profile.Host = profile.Host.Trim();
        profile.UserName = (profile.UserName ?? "").Trim();
        profile.Domain = (profile.Domain ?? "").Trim();
        if (string.IsNullOrWhiteSpace(profile.Id) || Find(profile.Id) is not null)
        {
            profile.Id = Guid.NewGuid().ToString("N");
        }

        var now = DateTime.UtcNow;
        profile.CreatedAt = now;
        profile.UpdatedAt = now;
        _session.Data.Connections.Add(profile);
        Save();
        return profile;
    }

    public bool Update(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var existing = Find(profile.Id);
        if (existing is null)
        {
            return false;
        }

        var error = profile.Validate();
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(profile));
        }

        existing.DisplayName = (profile.DisplayName ?? "").Trim();
        existing.Host = profile.Host.Trim();
        existing.Port = profile.Port;
        existing.UserName = (profile.UserName ?? "").Trim();
        existing.Domain = (profile.Domain ?? "").Trim();
        existing.Password = profile.Password ?? "";
        existing.Color = profile.Color ?? "";
        existing.Group = (profile.Group ?? "").Trim();
        existing.Notes = profile.Notes ?? "";
        existing.AutoLogon = profile.AutoLogon;
        existing.DesktopWidth = profile.DesktopWidth;
        existing.DesktopHeight = profile.DesktopHeight;
        existing.RedirectClipboard = profile.RedirectClipboard;
        existing.RedirectAudio = profile.RedirectAudio;
        existing.RedirectDrives = profile.RedirectDrives;
        existing.RedirectPrinters = profile.RedirectPrinters;
        existing.RedirectSmartCards = profile.RedirectSmartCards;
        existing.EnableAutoReconnect = profile.EnableAutoReconnect;
        existing.ConnectToAdministerServer = profile.ConnectToAdministerServer;
        existing.PerfColorDepth16 = profile.PerfColorDepth16;
        existing.PerfDisableBitmapCache = profile.PerfDisableBitmapCache;
        existing.PerfDisableVisualEffects = profile.PerfDisableVisualEffects;
        existing.PerfDisableRedirection = profile.PerfDisableRedirection;
        existing.Enabled = profile.Enabled;
        existing.UpdatedAt = DateTime.UtcNow;
        Save();
        return true;
    }

    public bool Rename(string id, string displayName)
    {
        var c = Find(id);
        if (c is null)
        {
            return false;
        }

        c.DisplayName = (displayName ?? "").Trim();
        c.UpdatedAt = DateTime.UtcNow;
        Save();
        return true;
    }

    public bool SetColor(string id, string color)
    {
        var c = Find(id);
        if (c is null)
        {
            return false;
        }

        c.Color = color ?? "";
        c.UpdatedAt = DateTime.UtcNow;
        Save();
        return true;
    }

    public bool SetEnabled(string id, bool enabled)
    {
        var c = Find(id);
        if (c is null)
        {
            return false;
        }

        c.Enabled = enabled;
        c.UpdatedAt = DateTime.UtcNow;
        Save();
        return true;
    }

    /// <summary>更新指定连接的备注（支持多行，按 CSV 约定统一为 \n 并去除首尾空白），并立即加密持久化。</summary>
    public bool SetNotes(string id, string? notes)
    {
        var c = Find(id);
        if (c is null)
        {
            return false;
        }

        c.Notes = (notes ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        c.UpdatedAt = DateTime.UtcNow;
        Save();
        return true;
    }

    /// <summary>把指定连接移动到列表中的新位置（用于左侧列表拖拽排序），并立即持久化。</summary>
    public bool Move(string id, int newIndex)
    {
        var list = _session.Data.Connections;
        var oldIndex = list.FindIndex(c => string.Equals(c.Id, id, StringComparison.Ordinal));
        if (oldIndex < 0)
        {
            return false;
        }

        newIndex = Math.Clamp(newIndex, 0, list.Count - 1);
        if (newIndex == oldIndex)
        {
            return false;
        }

        var item = list[oldIndex];
        list.RemoveAt(oldIndex);
        list.Insert(newIndex, item);
        Save();
        return true;
    }

    public bool Remove(string id)
    {
        var removed = _session.Data.Connections.RemoveAll(c => string.Equals(c.Id, id, StringComparison.Ordinal));
        if (removed == 0)
        {
            return false;
        }

        Save();
        return true;
    }

    public void Save() => _session.Save();
}

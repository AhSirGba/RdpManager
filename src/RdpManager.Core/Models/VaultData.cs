namespace RdpManager.Core.Models;

/// <summary>Vault 解密后的完整内容。</summary>
public sealed class VaultData
{
    public List<ConnectionProfile> Connections { get; set; } = new();
    public AppSettings Settings { get; set; } = new();

    /// <summary>简单且宽松的反序列化修复：确保集合/设置非空。</summary>
    public void Normalize()
    {
        Connections ??= new List<ConnectionProfile>();
        Settings ??= new AppSettings();
        Connections.RemoveAll(c => c is null);
        foreach (var c in Connections)
        {
            if (string.IsNullOrWhiteSpace(c.Id))
            {
                c.Id = Guid.NewGuid().ToString("N");
            }
        }
    }
}

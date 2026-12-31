namespace RdpManager.Core.Security;

/// <summary>登录密码不正确。</summary>
public sealed class InvalidPasswordException : Exception
{
    public InvalidPasswordException() : base("登录密码不正确。")
    {
    }
}

/// <summary>恢复码不正确。恢复码校验失败只应提示恢复码错误，不能泄露 Vault 内容。</summary>
public sealed class InvalidRecoveryCodeException : Exception
{
    public InvalidRecoveryCodeException() : base("恢复码不正确。")
    {
    }
}

/// <summary>当前 Vault 仍是 Format 1（尚未启用恢复码），或文件缺少恢复码槽。</summary>
public sealed class RecoveryNotAvailableException : Exception
{
    public RecoveryNotAvailableException() : base("当前数据尚未启用恢复码。请先用登录密码解锁，在「设置 → 重新生成恢复码」中启用。")
    {
    }
}

/// <summary>Vault 文件损坏、格式版本不支持或无法解密（非密码错误）。</summary>
public sealed class VaultCorruptedException : Exception
{
    public VaultCorruptedException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>落盘的 Vault 文件外层结构（Format 1 / Format 2 共用）。</summary>
internal sealed class VaultFile
{
    public int Format { get; set; } = 2;

    /// <summary>非空时：DPAPI（CurrentUser）保护后的 VaultEnvelope JSON 的 Base64。</summary>
    public string? Dpapi { get; set; }

    /// <summary>未使用 DPAPI 时的明文信封（内部仍是 AES-GCM 密文）。</summary>
    public VaultEnvelope? Payload { get; set; }
}

/// <summary>
/// Format 2 的密钥槽：用 KEK（由登录密码或恢复码经 PBKDF2 派生）以 AES-256-GCM 封装 32 字节数据密钥（DEK）。
/// 每个槽独立保存盐、nonce、认证标签与密文；AAD 绑定槽角色，防止密码槽与恢复码槽互换。
/// </summary>
internal sealed class VaultKeySlot
{
    public string Kdf { get; set; } = VaultService.KdfName;
    public int Iterations { get; set; } = VaultService.DefaultIterations;
    public string Salt { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Ciphertext { get; set; } = "";
}

/// <summary>
/// Vault 加密信封。
/// Format 1：PBKDF2(登录密码) 直接作为 AES-256-GCM 内容密钥（无恢复码，向后兼容）。
/// Format 2：随机 DEK 加密内容；PasswordKey 与 RecoveryKey 两个独立密钥槽各自封装 DEK，
///           忘记登录密码时可用恢复码解出 DEK 并重设密码。
/// </summary>
internal sealed class VaultEnvelope
{
    public int Format { get; set; } = 2;
    public string Kdf { get; set; } = VaultService.KdfName;

    /// <summary>Format 1 为内容 KDF 迭代次数；Format 2 记录密码槽迭代次数（仅供参考）。</summary>
    public int Iterations { get; set; } = VaultService.DefaultIterations;

    /// <summary>Format 1 的密码盐；Format 2 的密码盐位于 PasswordKey 中。</summary>
    public string? Salt { get; set; }

    /// <summary>Format 2：登录密码封装 DEK 的密钥槽。</summary>
    public VaultKeySlot? PasswordKey { get; set; }

    /// <summary>Format 2：恢复码封装 DEK 的密钥槽。</summary>
    public VaultKeySlot? RecoveryKey { get; set; }

    /// <summary>内容密文 nonce（Format 1 用密码派生密钥加密；Format 2 用 DEK 加密）。</summary>
    public string Nonce { get; set; } = "";

    /// <summary>内容认证标签。</summary>
    public string Tag { get; set; } = "";

    /// <summary>内容密文。</summary>
    public string Ciphertext { get; set; } = "";
}

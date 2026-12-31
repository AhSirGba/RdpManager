namespace RdpManager.Core.Security;

public enum UnlockStatus
{
    Success,
    /// <summary>密码错误，仍可重试。</summary>
    WrongPassword,
    /// <summary>连续失败次数过多，正在冷却。</summary>
    Throttled,
    /// <summary>Vault 尚未初始化（首次运行需要设置密码）。</summary>
    NotInitialized,
    /// <summary>Vault 文件损坏或无法读取。</summary>
    Corrupted,
    /// <summary>输入不合法（如新密码太短）。</summary>
    InvalidInput,
    /// <summary>恢复码不正确，仍可重试。</summary>
    InvalidRecoveryCode,
    /// <summary>当前 Vault 仍是 Format 1，尚未启用恢复码。</summary>
    RecoveryNotAvailable,
}

public sealed class UnlockResult
{
    public UnlockStatus Status { get; init; }
    public VaultSession? Session { get; init; }
    /// <summary>当 Status == Throttled 时表示还需等待多久。</summary>
    public TimeSpan RetryAfter { get; init; }
    public string Message { get; init; } = "";
    /// <summary>首次初始化成功后返回本次生成的恢复码明文（只出现这一次）。</summary>
    public string? RecoveryCode { get; init; }

    public bool Succeeded => Status == UnlockStatus.Success && Session is not null;
}

/// <summary>
/// 登录门禁：封装 Vault 解锁，并实现连续失败限速（默认 5 次错误后冷却 60 秒）。
/// 冷却状态仅保存在内存中（重启应用即可重新尝试，但每次尝试仍受 PBKDF2 600k 次迭代的成本约束）。
/// </summary>
public sealed class AuthService
{
    public const int DefaultMaxAttempts = 5;

    private readonly VaultService _vault;
    private readonly Func<DateTime> _utcNow;
    private int _consecutiveFailures;
    private DateTime _lockedUntilUtc = DateTime.MinValue;

    public AuthService(VaultService vault, Func<DateTime>? utcNow = null)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public int MaxAttempts { get; init; } = DefaultMaxAttempts;

    public TimeSpan Cooldown { get; init; } = TimeSpan.FromSeconds(60);

    public VaultService Vault => _vault;

    public bool IsInitialized => _vault.IsInitialized;

    /// <summary>当前 Vault 是否已启用恢复码（Format 2）。</summary>
    public bool SupportsRecovery => _vault.SupportsRecovery;

    /// <summary>当前冷却中时返回剩余时间，否则返回 null。</summary>
    public TimeSpan? CurrentCooldown
    {
        get
        {
            var now = _utcNow();
            var remaining = _lockedUntilUtc - now;
            return remaining > TimeSpan.Zero ? remaining : null;
        }
    }

    /// <summary>首次设置登录密码并创建 Vault。</summary>
    public UnlockResult Initialize(string password, Models.VaultData? seed = null, bool useDpapi = true)
    {
        var error = VaultService.ValidatePassword(password);
        if (error is not null)
        {
            return new UnlockResult { Status = UnlockStatus.InvalidInput, Message = error };
        }

        if (_vault.IsInitialized)
        {
            return new UnlockResult { Status = UnlockStatus.InvalidInput, Message = "登录密码已经设置过。" };
        }

        try
        {
            var session = _vault.Create(password, seed, useDpapi);
            Reset();
            return new UnlockResult
            {
                Status = UnlockStatus.Success,
                Session = session,
                RecoveryCode = session.RecoveryCode,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new UnlockResult { Status = UnlockStatus.Corrupted, Message = "无法创建 Vault 文件：" + ex.Message };
        }
    }

    /// <summary>用登录密码解锁 Vault（带失败冷却）。</summary>
    public UnlockResult Unlock(string password)
    {
        var now = _utcNow();
        if (now < _lockedUntilUtc)
        {
            var remaining = _lockedUntilUtc - now;
            return new UnlockResult
            {
                Status = UnlockStatus.Throttled,
                RetryAfter = remaining,
                Message = $"尝试次数过多，请在 {Math.Ceiling(remaining.TotalSeconds):0} 秒后重试。",
            };
        }

        if (!_vault.IsInitialized)
        {
            return new UnlockResult { Status = UnlockStatus.NotInitialized, Message = "尚未设置登录密码。" };
        }

        try
        {
            var session = _vault.Unlock(password);
            Reset();
            return new UnlockResult { Status = UnlockStatus.Success, Session = session };
        }
        catch (InvalidPasswordException)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures >= MaxAttempts)
            {
                _consecutiveFailures = 0;
                _lockedUntilUtc = now + Cooldown;
                return new UnlockResult
                {
                    Status = UnlockStatus.Throttled,
                    RetryAfter = Cooldown,
                    Message = $"密码连续错误 {MaxAttempts} 次，请 {Math.Ceiling(Cooldown.TotalSeconds):0} 秒后再试。",
                };
            }

            var left = MaxAttempts - _consecutiveFailures;
            return new UnlockResult
            {
                Status = UnlockStatus.WrongPassword,
                Message = $"登录密码不正确，还可尝试 {left} 次。",
            };
        }
        catch (VaultCorruptedException ex)
        {
            return new UnlockResult { Status = UnlockStatus.Corrupted, Message = ex.Message };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new UnlockResult { Status = UnlockStatus.Corrupted, Message = "无法读取 Vault 文件：" + ex.Message };
        }
    }

    /// <summary>
    /// 使用恢复码重置登录密码并解锁：验证恢复码 → 用新密码重新封装数据密钥。
    /// 恢复码错误与登录密码错误共用失败冷却；重置成功后旧密码立即失效，原恢复码保持不变。
    /// </summary>
    public UnlockResult ResetPasswordWithRecovery(string recoveryCode, string newPassword)
    {
        var passwordError = VaultService.ValidatePassword(newPassword);
        if (passwordError is not null)
        {
            return new UnlockResult { Status = UnlockStatus.InvalidInput, Message = passwordError };
        }

        var now = _utcNow();
        if (now < _lockedUntilUtc)
        {
            var remaining = _lockedUntilUtc - now;
            return new UnlockResult
            {
                Status = UnlockStatus.Throttled,
                RetryAfter = remaining,
                Message = $"尝试次数过多，请在 {Math.Ceiling(remaining.TotalSeconds):0} 秒后重试。",
            };
        }

        if (!_vault.IsInitialized)
        {
            return new UnlockResult { Status = UnlockStatus.NotInitialized, Message = "尚未设置登录密码。" };
        }

        if (!_vault.SupportsRecovery)
        {
            return new UnlockResult
            {
                Status = UnlockStatus.RecoveryNotAvailable,
                Message = "当前数据尚未启用恢复码。请先用登录密码解锁，在「设置 → 重新生成恢复码」中启用。",
            };
        }

        try
        {
            var session = _vault.ResetPasswordWithRecovery(recoveryCode, newPassword);
            Reset();
            return new UnlockResult { Status = UnlockStatus.Success, Session = session };
        }
        catch (InvalidRecoveryCodeException)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures >= MaxAttempts)
            {
                _consecutiveFailures = 0;
                _lockedUntilUtc = now + Cooldown;
                return new UnlockResult
                {
                    Status = UnlockStatus.Throttled,
                    RetryAfter = Cooldown,
                    Message = $"恢复码连续错误 {MaxAttempts} 次，请 {Math.Ceiling(Cooldown.TotalSeconds):0} 秒后再试。",
                };
            }

            var left = MaxAttempts - _consecutiveFailures;
            return new UnlockResult
            {
                Status = UnlockStatus.InvalidRecoveryCode,
                Message = $"恢复码不正确，还可尝试 {left} 次。",
            };
        }
        catch (RecoveryNotAvailableException ex)
        {
            return new UnlockResult { Status = UnlockStatus.RecoveryNotAvailable, Message = ex.Message };
        }
        catch (VaultCorruptedException ex)
        {
            return new UnlockResult { Status = UnlockStatus.Corrupted, Message = ex.Message };
        }
        catch (ArgumentException ex)
        {
            return new UnlockResult { Status = UnlockStatus.InvalidInput, Message = ex.Message };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new UnlockResult { Status = UnlockStatus.Corrupted, Message = "无法写入 Vault 文件：" + ex.Message };
        }
    }

    /// <summary>清除失败计数/冷却（登录成功后调用）。</summary>
    public void Reset()
    {
        _consecutiveFailures = 0;
        _lockedUntilUtc = DateTime.MinValue;
    }
}

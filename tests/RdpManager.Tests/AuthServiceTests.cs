using RdpManager.Core.Models;
using RdpManager.Core.Security;

namespace RdpManager.Tests;

public sealed class AuthServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpmanager-auth-tests-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public AuthServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // 忽略清理失败
        }
    }

    private AuthService NewAuth()
    {
        var vault = new VaultService(Path.Combine(_dir, "vault.json"), VaultService.MinIterations);
        return new AuthService(vault, () => _now) { Cooldown = TimeSpan.FromSeconds(60) };
    }

    [Fact]
    public void NotInitialized_Until_Initialize_Is_Called()
    {
        var auth = NewAuth();
        Assert.False(auth.IsInitialized);
        var r = auth.Unlock("anything");
        Assert.Equal(UnlockStatus.NotInitialized, r.Status);
        Assert.False(r.Succeeded);
    }

    [Fact]
    public void Initialize_Then_Unlock_Succeeds()
    {
        var auth = NewAuth();
        var init = auth.Initialize("master-pass-123", new VaultData(), useDpapi: false);
        Assert.True(init.Succeeded);
        init.Session!.Dispose();

        Assert.True(auth.IsInitialized);
        var r = auth.Unlock("master-pass-123");
        Assert.Equal(UnlockStatus.Success, r.Status);
        Assert.NotNull(r.Session);
        r.Session!.Dispose();
    }

    [Fact]
    public void Wrong_Password_Counts_Down_Then_Throttles_For_Cooldown()
    {
        var auth = NewAuth();
        auth.Initialize("master-pass-123", new VaultData(), useDpapi: false).Session!.Dispose();

        for (var i = 1; i < AuthService.DefaultMaxAttempts; i++)
        {
            var r = auth.Unlock("wrong");
            Assert.Equal(UnlockStatus.WrongPassword, r.Status);
            Assert.Contains((AuthService.DefaultMaxAttempts - i).ToString(), r.Message);
        }

        // 第 5 次错误 → 进入冷却
        var throttled = auth.Unlock("wrong");
        Assert.Equal(UnlockStatus.Throttled, throttled.Status);
        Assert.True(throttled.RetryAfter > TimeSpan.Zero);

        // 冷却期内即使密码正确也拒绝
        var during = auth.Unlock("master-pass-123");
        Assert.Equal(UnlockStatus.Throttled, during.Status);

        // 冷却结束后恢复
        _now = _now.AddSeconds(61);
        var ok = auth.Unlock("master-pass-123");
        Assert.Equal(UnlockStatus.Success, ok.Status);
        ok.Session!.Dispose();
    }

    [Fact]
    public void Successful_Unlock_Resets_Failure_Counter()
    {
        var auth = NewAuth();
        auth.Initialize("master-pass-123", new VaultData(), useDpapi: false).Session!.Dispose();

        Assert.Equal(UnlockStatus.WrongPassword, auth.Unlock("wrong").Status);
        Assert.Equal(UnlockStatus.WrongPassword, auth.Unlock("wrong").Status);
        Assert.Equal(UnlockStatus.Success, auth.Unlock("master-pass-123").Status);

        // 计数已重置：再错 4 次仍只是 WrongPassword
        for (var i = 0; i < AuthService.DefaultMaxAttempts - 1; i++)
        {
            Assert.Equal(UnlockStatus.WrongPassword, auth.Unlock("wrong").Status);
        }
    }

    [Fact]
    public void Initialize_Rejects_Weak_Password_With_InvalidInput()
    {
        var auth = NewAuth();
        var r = auth.Initialize("ab");
        Assert.Equal(UnlockStatus.InvalidInput, r.Status);
        Assert.False(auth.IsInitialized);
    }

    [Fact]
    public void Corrupted_Vault_Returns_Corrupted_Status()
    {
        File.WriteAllText(Path.Combine(_dir, "vault.json"), "garbage");
        var auth = NewAuth();
        var r = auth.Unlock("master-pass-123");
        Assert.Equal(UnlockStatus.Corrupted, r.Status);
        Assert.False(r.Succeeded);
    }

    [Fact]
    public void Initialize_Returns_RecoveryCode_And_ResetPasswordWithRecovery_Works()
    {
        var auth = NewAuth();
        var init = auth.Initialize("master-pass-123", new VaultData(), useDpapi: false);
        Assert.True(init.Succeeded);
        Assert.NotNull(init.RecoveryCode);
        Assert.Equal(init.RecoveryCode, init.Session!.RecoveryCode);
        init.Session.Dispose();

        Assert.True(auth.SupportsRecovery);
        var reset = auth.ResetPasswordWithRecovery(init.RecoveryCode!, "new-master-pass-456");
        Assert.Equal(UnlockStatus.Success, reset.Status);
        Assert.NotNull(reset.Session);
        Assert.Null(reset.RecoveryCode);
        reset.Session!.Dispose();

        Assert.Equal(UnlockStatus.WrongPassword, auth.Unlock("master-pass-123").Status);
        var unlocked = auth.Unlock("new-master-pass-456");
        Assert.Equal(UnlockStatus.Success, unlocked.Status);
        unlocked.Session!.Dispose();
    }

    [Fact]
    public void Wrong_RecoveryCode_Counts_Down_Then_Throttles()
    {
        var auth = NewAuth();
        var init = auth.Initialize("master-pass-123", new VaultData(), useDpapi: false);
        var code = init.RecoveryCode!;
        init.Session!.Dispose();

        for (var i = 1; i < AuthService.DefaultMaxAttempts; i++)
        {
            var r = auth.ResetPasswordWithRecovery("0000-0000-0000-0000-0000", "new-master-pass-456");
            Assert.Equal(UnlockStatus.InvalidRecoveryCode, r.Status);
            Assert.Contains((AuthService.DefaultMaxAttempts - i).ToString(), r.Message);
        }

        var throttled = auth.ResetPasswordWithRecovery("0000-0000-0000-0000-0000", "new-master-pass-456");
        Assert.Equal(UnlockStatus.Throttled, throttled.Status);
        Assert.True(throttled.RetryAfter > TimeSpan.Zero);

        // 冷却期内即使恢复码正确也拒绝
        var blocked = auth.ResetPasswordWithRecovery(code, "new-master-pass-456");
        Assert.Equal(UnlockStatus.Throttled, blocked.Status);

        _now = _now.AddSeconds(61);
        var ok = auth.ResetPasswordWithRecovery(code, "new-master-pass-456");
        Assert.Equal(UnlockStatus.Success, ok.Status);
        Assert.NotNull(ok.Session);
        ok.Session!.Dispose();
    }

    [Fact]
    public void ResetPasswordWithRecovery_Rejects_Weak_NewPassword_With_InvalidInput()
    {
        var auth = NewAuth();
        var init = auth.Initialize("master-pass-123", new VaultData(), useDpapi: false);
        var code = init.RecoveryCode!;
        init.Session!.Dispose();

        var r = auth.ResetPasswordWithRecovery(code, "short");
        Assert.Equal(UnlockStatus.InvalidInput, r.Status);
        Assert.False(r.Succeeded);

        // 输入校验失败不应消耗恢复码尝试次数，原密码仍然有效
        var unlocked = auth.Unlock("master-pass-123");
        Assert.Equal(UnlockStatus.Success, unlocked.Status);
        unlocked.Session!.Dispose();
    }
}

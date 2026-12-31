using RdpManager.Core.Models;
using RdpManager.Core.Security;

namespace RdpManager.Tests;

public sealed class PasswordPolicyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpmanager-policy-tests-" + Guid.NewGuid().ToString("N"));

    public PasswordPolicyTests() => Directory.CreateDirectory(_dir);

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

    [Fact]
    public void Minimum_Length_Is_Eight()
    {
        Assert.Equal(8, VaultService.MinPasswordLength);
        Assert.NotNull(VaultService.ValidatePassword("1234567"));
        Assert.Null(VaultService.ValidatePassword("12345678"));
    }

    [Fact]
    public void Empty_Password_Has_Empty_Strength()
    {
        var r = PasswordPolicy.Evaluate("");
        Assert.Equal(PasswordStrengthLevel.Empty, r.Level);
        Assert.Equal(0, r.Score);
    }

    [Fact]
    public void Short_Password_Is_Weak()
    {
        var r = PasswordPolicy.Evaluate("abc123");
        Assert.Equal(PasswordStrengthLevel.Weak, r.Level);
        Assert.False(r.IsAcceptable);
    }

    [Fact]
    public void Common_Patterns_Are_Downgraded()
    {
        Assert.Equal(PasswordStrengthLevel.Weak, PasswordPolicy.Evaluate("12345678").Level);
        Assert.Equal(PasswordStrengthLevel.Weak, PasswordPolicy.Evaluate("password").Level);
        Assert.Equal(PasswordStrengthLevel.Weak, PasswordPolicy.Evaluate("aaaaaaaaaa").Level);
    }

    [Fact]
    public void Long_Mixed_Password_Is_Strong()
    {
        var r = PasswordPolicy.Evaluate("k9#Vt2!mLp7@Qw");
        Assert.Equal(PasswordStrengthLevel.Strong, r.Level);
        Assert.True(r.IsAcceptable);
    }

    [Fact]
    public void Long_Lowercase_Passphrase_Is_At_Least_Fair()
    {
        var r = PasswordPolicy.Evaluate("correcthorsebattery");
        Assert.True(r.IsAcceptable);
    }

    [Fact]
    public void Vault_Rejects_Seven_Char_And_Accepts_Eight_Char_Password()
    {
        var vault = new VaultService(Path.Combine(_dir, "vault.json"), VaultService.MinIterations);
        Assert.Throws<ArgumentException>(() => vault.Create("1234567", new VaultData(), useDpapi: false));
        using var session = vault.Create("12345678", new VaultData(), useDpapi: false);
        Assert.NotNull(session);
        using var reopened = vault.Unlock("12345678");
        Assert.NotNull(reopened);
    }
}

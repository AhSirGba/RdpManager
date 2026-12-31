using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RdpManager.Core.Models;
using RdpManager.Core.Security;

namespace RdpManager.Tests;

public sealed class VaultRecoveryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpmanager-recovery-tests-" + Guid.NewGuid().ToString("N"));

    public VaultRecoveryTests() => Directory.CreateDirectory(_dir);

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

    private string VaultPath => Path.Combine(_dir, "vault.json");

    private VaultService NewService() => new(VaultPath, VaultService.MinIterations);

    [Fact]
    public void Create_Uses_Format2_And_Generates_RecoveryCode_Not_Stored_Plaintext()
    {
        var svc = NewService();
        using var session = svc.Create("master-pass-123", new VaultData(), useDpapi: false);

        Assert.Equal(VaultService.CurrentFormat, session.Format);
        Assert.True(session.HasRecoveryCode);
        var code = session.RecoveryCode;
        Assert.NotNull(code);
        Assert.Matches("^[0-9A-Z]{4}(-[0-9A-Z]{4}){4}$", code);
        Assert.True(RecoveryCode.TryNormalize(code, out var normalized));
        Assert.Equal(20, normalized.Length);

        var raw = File.ReadAllText(VaultPath);
        Assert.DoesNotContain(code, raw);
        Assert.DoesNotContain(normalized, raw);
        Assert.DoesNotContain("master-pass-123", raw);

        var node = JsonNode.Parse(raw)!;
        Assert.Equal(2, node["format"]!.GetValue<int>());
        Assert.Equal(2, node["payload"]!["format"]!.GetValue<int>());
        Assert.NotNull(node["payload"]!["passwordKey"]);
        Assert.NotNull(node["payload"]!["recoveryKey"]);
        Assert.Null(node["payload"]!["salt"]);
    }

    [Fact]
    public void RecoveryCode_Normalizes_Case_Separators_And_Confusables()
    {
        var code = RecoveryCode.Generate();
        Assert.Equal(20, RecoveryCode.Normalize(code).Length);
        Assert.True(RecoveryCode.TryNormalize(code.ToLowerInvariant().Replace("-", " "), out var lowered));
        Assert.Equal(RecoveryCode.Normalize(code), lowered);

        // 用户容易把 0 看成 O、把 1 看成 I/L
        var normalized = RecoveryCode.Normalize(code);
        var mangled = normalized.Replace('0', 'O').Replace('1', 'I');
        Assert.Equal(normalized, RecoveryCode.Normalize(mangled));

        Assert.False(RecoveryCode.TryNormalize("too-short", out _));
        Assert.False(RecoveryCode.TryNormalize(new string('U', 20), out _));
        Assert.False(RecoveryCode.TryNormalize(null, out _));
    }

    [Fact]
    public void UnlockWithRecovery_Works_And_Wrong_Code_Fails()
    {
        var svc = NewService();
        string code;
        using (var s = svc.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            code = s.RecoveryCode!;
            s.Data.Connections.Add(new ConnectionProfile { Host = "recovery.example.com", Password = "pw" });
            s.Save();
        }

        Assert.Throws<InvalidRecoveryCodeException>(() => svc.UnlockWithRecovery("0000-0000-0000-0000-0000"));

        var normalized = RecoveryCode.Normalize(code);
        using var unlocked = svc.UnlockWithRecovery(normalized.ToLowerInvariant());
        Assert.Equal(VaultService.CurrentFormat, unlocked.Format);
        Assert.Equal("recovery.example.com", unlocked.Data.Connections[0].Host);
        Assert.Null(unlocked.RecoveryCode);
    }

    [Fact]
    public void ResetPasswordWithRecovery_ChangesPassword_KeepsDataAndRecoveryCode()
    {
        var svc = NewService();
        string code;
        using (var s = svc.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            code = s.RecoveryCode!;
            s.Data.Connections.Add(new ConnectionProfile { Host = "keep.example.com", Password = "pw" });
            s.Save();
        }

        Assert.Throws<InvalidRecoveryCodeException>(() => svc.ResetPasswordWithRecovery("1111-1111-1111-1111-1111", "new-password-456"));

        var normalized = RecoveryCode.Normalize(code);
        using (var reset = svc.ResetPasswordWithRecovery(normalized.ToLowerInvariant(), "new-password-456"))
        {
            Assert.Equal(VaultService.CurrentFormat, reset.Format);
            Assert.Equal("keep.example.com", reset.Data.Connections[0].Host);
            Assert.Equal("pw", reset.Data.Connections[0].Password);
            Assert.Null(reset.RecoveryCode);
        }

        Assert.Throws<InvalidPasswordException>(() => svc.Unlock("master-pass-123"));
        using (var withNew = svc.Unlock("new-password-456"))
        {
            Assert.Equal("keep.example.com", withNew.Data.Connections[0].Host);
        }

        // 按设计，恢复码在主动“重新生成”前保持有效
        using var withCode = svc.UnlockWithRecovery(code);
        Assert.Equal("keep.example.com", withCode.Data.Connections[0].Host);
    }

    [Fact]
    public void RegenerateRecoveryCode_InvalidatesOldCode_AndKeepsPasswordAndData()
    {
        var svc = NewService();
        string oldCode;
        string newCode;
        using (var s = svc.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            oldCode = s.RecoveryCode!;
            s.Data.Connections.Add(new ConnectionProfile { Host = "persist.example.com" });
            s.Save();
            newCode = s.RegenerateRecoveryCode();
            Assert.Equal(newCode, s.RecoveryCode);
            Assert.NotEqual(oldCode, newCode);
        }

        Assert.Throws<InvalidRecoveryCodeException>(() => svc.UnlockWithRecovery(oldCode));
        using (var viaNew = svc.UnlockWithRecovery(newCode))
        {
            Assert.Equal("persist.example.com", viaNew.Data.Connections[0].Host);
        }

        using (var viaPassword = svc.Unlock("master-pass-123"))
        {
            Assert.Equal("persist.example.com", viaPassword.Data.Connections[0].Host);
        }
    }

    [Fact]
    public void ChangePassword_KeepsRecoveryCodeValid_AndInvalidatesOldPassword()
    {
        var svc = NewService();
        string code;
        using (var s = svc.Create("old-password-123", new VaultData(), useDpapi: false))
        {
            code = s.RecoveryCode!;
            s.ChangePassword("new-password-456");
            Assert.Null(s.RecoveryCode);
        }

        Assert.Throws<InvalidPasswordException>(() => svc.Unlock("old-password-123"));
        using (svc.Unlock("new-password-456"))
        {
        }

        using var viaRecovery = svc.UnlockWithRecovery(code);
        Assert.True(viaRecovery.HasRecoveryCode);
    }

    [Fact]
    public void LegacyFormat1_RemainsReadable_AndMigratesToFormat2OnRegenerateRecovery()
    {
        var legacyData = new VaultData();
        legacyData.Connections.Add(new ConnectionProfile { Host = "legacy.example.com", Password = "legacy-pw" });
        WriteLegacyVault("legacy-pass-123", legacyData);

        var raw = File.ReadAllText(VaultPath);
        Assert.Contains("\"format\": 1", raw);

        var svc = NewService();
        Assert.False(svc.SupportsRecovery);
        Assert.Throws<RecoveryNotAvailableException>(() => svc.UnlockWithRecovery("0000-0000-0000-0000-0000"));

        string recoveryCode;
        using (var legacy = svc.Unlock("legacy-pass-123"))
        {
            Assert.Equal(VaultService.LegacyFormat, legacy.Format);
            Assert.False(legacy.HasRecoveryCode);
            Assert.Equal("legacy.example.com", legacy.Data.Connections[0].Host);
            recoveryCode = legacy.RegenerateRecoveryCode();
            Assert.Equal(VaultService.CurrentFormat, legacy.Format);
            Assert.True(legacy.HasRecoveryCode);
        }

        Assert.True(svc.SupportsRecovery);
        var migrated = File.ReadAllText(VaultPath);
        Assert.Contains("\"format\": 2", migrated);
        Assert.DoesNotContain(recoveryCode, migrated);

        // 迁移不改变登录密码，数据也保持不变
        using (var byPassword = svc.Unlock("legacy-pass-123"))
        {
            Assert.Equal("legacy.example.com", byPassword.Data.Connections[0].Host);
            Assert.Equal("legacy-pw", byPassword.Data.Connections[0].Password);
        }

        // 迁移后恢复码可用于重置密码
        using (var reset = svc.ResetPasswordWithRecovery(recoveryCode, "after-migrate-456"))
        {
            Assert.Equal("legacy.example.com", reset.Data.Connections[0].Host);
        }

        Assert.Throws<InvalidPasswordException>(() => svc.Unlock("legacy-pass-123"));
        using (svc.Unlock("after-migrate-456"))
        {
        }
    }

    [Fact]
    public void Tampered_Format2_Data_Is_Rejected_As_Corrupted_Not_WrongPassword()
    {
        var svc = NewService();
        using (svc.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
        }

        var node = JsonNode.Parse(File.ReadAllText(VaultPath))!;
        var ct = node["payload"]!["ciphertext"]!.GetValue<string>();
        var chars = ct.ToCharArray();
        chars[0] = chars[0] == 'A' ? 'B' : 'A';
        node["payload"]!["ciphertext"] = new string(chars);
        File.WriteAllText(VaultPath, node.ToJsonString());

        Assert.Throws<VaultCorruptedException>(() => svc.Unlock("master-pass-123"));
    }

    [Fact]
    public void Tampered_RecoverySlot_Fails_Recovery_But_Password_Still_Works()
    {
        var svc = NewService();
        using (svc.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
        }

        var node = JsonNode.Parse(File.ReadAllText(VaultPath))!;
        var slot = node["payload"]!["recoveryKey"]!;
        var ct = slot["ciphertext"]!.GetValue<string>();
        var chars = ct.ToCharArray();
        chars[0] = chars[0] == 'A' ? 'B' : 'A';
        slot["ciphertext"] = new string(chars);
        File.WriteAllText(VaultPath, node.ToJsonString());

        Assert.Throws<InvalidRecoveryCodeException>(() => svc.UnlockWithRecovery("0000-0000-0000-0000-0000"));
        using var unlocked = svc.Unlock("master-pass-123");
        Assert.True(unlocked.HasRecoveryCode);
    }

    private void WriteLegacyVault(string password, VaultData data)
    {
        const int iterations = VaultService.MinIterations;
        var salt = RandomNumberGenerator.GetBytes(VaultService.SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(VaultService.NonceSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, VaultService.KeySize);
        var payloadJson = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(data, payloadJson);
        var saltText = Convert.ToBase64String(salt);
        var aad = Encoding.UTF8.GetBytes($"rdpmanager-vault|1|{VaultService.KdfName}|{iterations}|{saltText}");
        var ciphertext = VaultService.EncryptForTest(key, nonce, plaintext, aad, out var tag);
        var envelope = new VaultEnvelope
        {
            Format = 1,
            Kdf = VaultService.KdfName,
            Iterations = iterations,
            Salt = saltText,
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ciphertext = Convert.ToBase64String(ciphertext),
        };
        var file = new VaultFile { Format = 1, Payload = envelope };
        var fileJson = JsonSerializer.Serialize(file, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        });
        File.WriteAllText(VaultPath, fileJson, new UTF8Encoding(false));
    }
}

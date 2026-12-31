using System.Text;
using System.Text.Json.Nodes;
using RdpManager.Core.Models;
using RdpManager.Core.Security;

namespace RdpManager.Tests;

public sealed class VaultServiceTests : IDisposable
{
    private const int FastIterations = VaultService.MinIterations;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpmanager-tests-" + Guid.NewGuid().ToString("N"));

    public VaultServiceTests() => Directory.CreateDirectory(_dir);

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

    private VaultService NewService() => new(VaultPath, FastIterations);

    [Fact]
    public void Create_Then_Unlock_RoundTrips_All_Fields()
    {
        var svc = NewService();
        var data = new VaultData();
        data.Connections.Add(new ConnectionProfile
        {
            DisplayName = "生产服务器",
            Host = "10.0.0.5",
            Port = 3390,
            UserName = "administrator",
            Domain = "CORP",
            Password = "S3cret!Pass",
            Color = "#4F8CFF",
        });
        data.Settings.Theme = "Light";

        using (svc.Create("master-pass-123", data, useDpapi: true))
        {
        }

        Assert.True(svc.IsInitialized);
        using var session = svc.Unlock("master-pass-123");
        var c = Assert.Single(session.Data.Connections);
        Assert.Equal("生产服务器", c.DisplayName);
        Assert.Equal("10.0.0.5", c.Host);
        Assert.Equal(3390, c.Port);
        Assert.Equal("administrator", c.UserName);
        Assert.Equal("CORP", c.Domain);
        Assert.Equal("S3cret!Pass", c.Password);
        Assert.Equal("#4F8CFF", c.Color);
        Assert.Equal("Light", session.Data.Settings.Theme);
    }

    [Fact]
    public void Vault_File_With_Dpapi_Contains_No_Plaintext_Secrets()
    {
        var svc = NewService();
        var data = new VaultData();
        data.Connections.Add(new ConnectionProfile
        {
            DisplayName = "SecretHost",
            Host = "secret-host.internal",
            UserName = "secretuser",
            Password = "SuperSecretPassword!",
        });

        using (svc.Create("master-pass-123", data, useDpapi: true))
        {
        }

        var raw = File.ReadAllText(VaultPath, Encoding.UTF8);
        Assert.DoesNotContain("SuperSecretPassword!", raw);
        Assert.DoesNotContain("secret-host.internal", raw);
        Assert.DoesNotContain("secretuser", raw);
        Assert.DoesNotContain("master-pass-123", raw);
        Assert.Contains("\"dpapi\"", raw);

        // 文件可被同一 Windows 用户重新解锁
        using var s = svc.Unlock("master-pass-123");
        Assert.Equal("SuperSecretPassword!", s.Data.Connections[0].Password);
    }

    [Fact]
    public void Vault_Without_Dpapi_Uses_Plain_Envelope_And_Still_Hides_Secrets()
    {
        var svc = NewService();
        var data = new VaultData { Settings = new AppSettings { UseDpapi = false } };
        data.Connections.Add(new ConnectionProfile { Host = "192.168.1.9", Password = "p@ss-W0rd" });

        using (svc.Create("master-pass-123", data, useDpapi: false))
        {
        }

        var raw = File.ReadAllText(VaultPath);
        Assert.DoesNotContain("p@ss-W0rd", raw);
        Assert.DoesNotContain("192.168.1.9", raw);
        Assert.Contains("\"payload\"", raw);

        using var s = svc.Unlock("master-pass-123");
        Assert.Equal("p@ss-W0rd", s.Data.Connections[0].Password);
    }

    [Fact]
    public void Unlock_With_Wrong_Password_Throws_InvalidPassword()
    {
        var svc = NewService();
        using (svc.Create("correct-horse", new VaultData(), useDpapi: false))
        {
        }

        Assert.Throws<InvalidPasswordException>(() => svc.Unlock("wrong-horse"));
    }

    [Fact]
    public void Save_Persists_Changes_Across_Sessions()
    {
        var svc = NewService();
        using (var s = svc.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            s.Data.Connections.Add(new ConnectionProfile { Host = "a.example.com", Password = "pw1" });
            s.Save();
        }

        using (var s2 = svc.Unlock("master-pass-123"))
        {
            Assert.Equal("a.example.com", s2.Data.Connections[0].Host);
            Assert.Equal("pw1", s2.Data.Connections[0].Password);
            s2.Data.Connections[0].DisplayName = "改名后";
            s2.Save();
        }

        using (var s3 = svc.Unlock("master-pass-123"))
        {
            Assert.Equal("改名后", s3.Data.Connections[0].DisplayName);
        }
    }

    [Fact]
    public void ChangePassword_Invalidates_Old_Password_And_Keeps_Data()
    {
        var svc = NewService();
        using (var s = svc.Create("old-password", new VaultData(), useDpapi: false))
        {
            s.Data.Connections.Add(new ConnectionProfile { Host = "keepme.example.com" });
            s.ChangePassword("new-password");
        }

        Assert.Throws<InvalidPasswordException>(() => svc.Unlock("old-password"));
        using var s2 = svc.Unlock("new-password");
        Assert.Equal("keepme.example.com", s2.Data.Connections[0].Host);
    }

    [Fact]
    public void Tampered_Ciphertext_Is_Rejected()
    {
        var svc = NewService();
        using (svc.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
        }

        var json = File.ReadAllText(VaultPath);
        var node = JsonNode.Parse(json)!;
        var ct = node["payload"]!["ciphertext"]!.GetValue<string>();
        var chars = ct.ToCharArray();
        chars[0] = chars[0] == 'A' ? 'B' : 'A';
        node["payload"]!["ciphertext"] = new string(chars);
        File.WriteAllText(VaultPath, node.ToJsonString());

        var ex = Assert.ThrowsAny<Exception>(() => svc.Unlock("master-pass-123"));
        Assert.True(ex is InvalidPasswordException or VaultCorruptedException);
    }

    [Fact]
    public void Garbage_File_Throws_VaultCorrupted()
    {
        File.WriteAllText(VaultPath, "not a vault at all");
        var svc = NewService();
        Assert.Throws<VaultCorruptedException>(() => svc.Unlock("whatever"));
    }

    [Fact]
    public void Create_Rejects_Short_Or_Empty_Password()
    {
        var svc = NewService();
        Assert.Throws<ArgumentException>(() => svc.Create(""));
        Assert.Throws<ArgumentException>(() => svc.Create("abc"));
        Assert.False(svc.IsInitialized);
    }

    [Fact]
    public void Create_Refuses_To_Overwrite_Existing_Vault()
    {
        var svc = NewService();
        using (svc.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
        }

        Assert.Throws<InvalidOperationException>(() => svc.Create("another-pass", new VaultData(), useDpapi: false));
    }
}

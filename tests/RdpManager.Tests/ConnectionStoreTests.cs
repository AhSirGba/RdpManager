using RdpManager.Core.Models;
using RdpManager.Core.Security;
using RdpManager.Core.Services;

namespace RdpManager.Tests;

public sealed class ConnectionStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpmanager-store-tests-" + Guid.NewGuid().ToString("N"));
    private readonly VaultService _vault;

    public ConnectionStoreTests()
    {
        Directory.CreateDirectory(_dir);
        _vault = new VaultService(Path.Combine(_dir, "vault.json"), VaultService.MinIterations);
    }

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
    public void Add_Update_Rename_SetColor_Remove_Persist_Through_Vault()
    {
        string id;
        using (var session = _vault.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            var store = new ConnectionStore(session);
            var added = store.Add(new ConnectionProfile { Host = "10.0.0.1", UserName = "u1", Password = "p1" });
            id = added.Id;
            Assert.Single(store.Connections);
            Assert.False(string.IsNullOrWhiteSpace(id));

            Assert.True(store.Rename(id, "一号机"));
            Assert.True(store.SetColor(id, "#FF8A3D"));

            var edited = store.Find(id)!.Clone();
            edited.DisplayName = "一号机-改";
            edited.Host = "10.0.0.2";
            edited.Port = 3390;
            edited.Password = "p2";
            Assert.True(store.Update(edited));

            var second = store.Add(new ConnectionProfile { Host = "10.0.0.3" });
            Assert.Equal(2, store.Connections.Count);
            Assert.True(store.Remove(second.Id));
            Assert.Single(store.Connections);
        }

        using (var reopened = _vault.Unlock("master-pass-123"))
        {
            var store = new ConnectionStore(reopened);
            var c = Assert.Single(store.Connections);
            Assert.Equal(id, c.Id);
            Assert.Equal("一号机-改", c.DisplayName);
            Assert.Equal("10.0.0.2", c.Host);
            Assert.Equal(3390, c.Port);
            Assert.Equal("p2", c.Password);
            Assert.Equal("#FF8A3D", c.Color);
        }
    }

    [Fact]
    public void Add_Rejects_Invalid_Profile_And_Missing_Ids_Return_False()
    {
        using var session = _vault.Create("master-pass-123", new VaultData(), useDpapi: false);
        var store = new ConnectionStore(session);

        Assert.Throws<ArgumentException>(() => store.Add(new ConnectionProfile { Host = "" }));
        Assert.Throws<ArgumentException>(() => store.Add(new ConnectionProfile { Host = "h", Port = 70000 }));
        Assert.Empty(store.Connections);

        Assert.False(store.Update(new ConnectionProfile { Id = "missing", Host = "h" }));
        Assert.False(store.Rename("missing", "x"));
        Assert.False(store.SetColor("missing", "#fff"));
        Assert.False(store.SetNotes("missing", "x"));
        Assert.False(store.Remove("missing"));
    }

    [Fact]
    public void Add_Assigns_New_Id_When_Duplicate_Id_Provided()
    {
        using var session = _vault.Create("master-pass-123", new VaultData(), useDpapi: false);
        var store = new ConnectionStore(session);

        var first = store.Add(new ConnectionProfile { Host = "a" });
        var dup = store.Add(new ConnectionProfile { Id = first.Id, Host = "b" });
        Assert.NotEqual(first.Id, dup.Id);
        Assert.Equal(2, store.Connections.Count);
    }

    [Fact]
    public void Enabled_Flag_Defaults_True_And_Persists_Toggle()
    {
        string id;
        using (var session = _vault.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            var store = new ConnectionStore(session);
            var added = store.Add(new ConnectionProfile { Host = "10.0.0.8", DisplayName = "开关测试" });
            id = added.Id;
            Assert.True(added.Enabled);

            Assert.True(store.SetEnabled(id, false));
            Assert.False(store.Find(id)!.Enabled);

            // Update 不应意外重置启用状态
            var copy = store.Find(id)!.Clone();
            copy.DisplayName = "改名后";
            store.Update(copy);
            Assert.False(store.Find(id)!.Enabled);
        }

        using (var session = _vault.Unlock("master-pass-123"))
        {
            var store = new ConnectionStore(session);
            Assert.False(store.Find(id)!.Enabled);
            Assert.True(store.SetEnabled(id, true));
            Assert.True(store.Find(id)!.Enabled);
            Assert.False(store.SetEnabled("missing", false));
        }
    }

    [Fact]
    public void Move_Reorders_Connections_And_Persists_Order()
    {
        string a, b, c;
        using (var session = _vault.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            var store = new ConnectionStore(session);
            a = store.Add(new ConnectionProfile { Host = "10.0.0.1", DisplayName = "A" }).Id;
            b = store.Add(new ConnectionProfile { Host = "10.0.0.2", DisplayName = "B" }).Id;
            c = store.Add(new ConnectionProfile { Host = "10.0.0.3", DisplayName = "C" }).Id;

            Assert.True(store.Move(c, 0));
            Assert.Equal(new[] { "C", "A", "B" }, store.Connections.Select(x => x.DisplayName).ToArray());

            Assert.True(store.Move(c, 2));
            Assert.Equal(new[] { "A", "B", "C" }, store.Connections.Select(x => x.DisplayName).ToArray());

            // 越界索引钳制到末尾；相同位置、未知 Id 返回 false
            Assert.True(store.Move(a, 999));
            Assert.Equal(new[] { "B", "C", "A" }, store.Connections.Select(x => x.DisplayName).ToArray());
            Assert.False(store.Move(a, 2));
            Assert.False(store.Move("missing", 0));
        }

        using (var session = _vault.Unlock("master-pass-123"))
        {
            var store = new ConnectionStore(session);
            Assert.Equal(new[] { "B", "C", "A" }, store.Connections.Select(x => x.DisplayName).ToArray());
        }
    }

    [Fact]
    public void PerHost_Perf_Options_Are_Updated_And_Persisted()
    {
        string id;
        using (var session = _vault.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            var store = new ConnectionStore(session);
            var added = store.Add(new ConnectionProfile { Host = "10.0.0.9" });
            id = added.Id;
            // 新连接默认：仅关闭视觉特效
            Assert.False(added.PerfColorDepth16);
            Assert.False(added.PerfDisableBitmapCache);
            Assert.True(added.PerfDisableVisualEffects);
            Assert.False(added.PerfDisableRedirection);

            var edited = store.Find(id)!.Clone();
            edited.PerfColorDepth16 = true;
            edited.PerfDisableBitmapCache = true;
            edited.PerfDisableVisualEffects = false;
            edited.PerfDisableRedirection = true;
            Assert.True(store.Update(edited));
        }

        using (var session = _vault.Unlock("master-pass-123"))
        {
            var store = new ConnectionStore(session);
            var p = store.Find(id)!;
            Assert.True(p.PerfColorDepth16);
            Assert.True(p.PerfDisableBitmapCache);
            Assert.False(p.PerfDisableVisualEffects);
            Assert.True(p.PerfDisableRedirection);
        }
    }

    [Fact]
    public void Notes_SetNormalizedMultiline_PersistedAndSurviveUnrelatedUpdate()
    {
        string id;
        using (var session = _vault.Create("master-pass-123", new VaultData(), useDpapi: false))
        {
            var store = new ConnectionStore(session);
            id = store.Add(new ConnectionProfile { Host = "10.0.0.20", DisplayName = "备注节点" }).Id;

            Assert.True(store.SetNotes(id, "  今日事项：\r\n1. 备份数据库\r\n\r\n2. 巡检  "));
            Assert.Equal("今日事项：\n1. 备份数据库\n\n2. 巡检", store.Find(id)!.Notes);

            // 编辑连接其他字段时不应丢失备注
            var copy = store.Find(id)!.Clone();
            copy.DisplayName = "备注节点-改名";
            Assert.True(store.Update(copy));
            Assert.Equal("今日事项：\n1. 备份数据库\n\n2. 巡检", store.Find(id)!.Notes);

            // 清空并保存
            Assert.True(store.SetNotes(id, "   "));
            Assert.Equal("", store.Find(id)!.Notes);
            Assert.True(store.SetNotes(id, "第二天的记录"));
        }

        using (var session = _vault.Unlock("master-pass-123"))
        {
            var store = new ConnectionStore(session);
            Assert.Equal("第二天的记录", store.Find(id)!.Notes);
        }
    }
}

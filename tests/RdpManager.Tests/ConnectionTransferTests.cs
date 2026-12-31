using RdpManager.Core.Models;
using RdpManager.Core.Transfer;

namespace RdpManager.Tests;

public sealed class ConnectionTransferTests
{
    [Fact]
    public void Template_Parses_Into_Two_Valid_Profiles()
    {
        var result = ConnectionTransfer.Parse(ConnectionTransfer.BuildTemplate());
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Profiles.Count);
        Assert.Equal("办公电脑", result.Profiles[0].DisplayName);
        Assert.Equal("192.168.1.10", result.Profiles[0].Host);
        Assert.Equal(3389, result.Profiles[0].Port);
        Assert.Equal(1920, result.Profiles[0].DesktopWidth);
        Assert.Equal(1080, result.Profiles[0].DesktopHeight);
        Assert.Equal("#4C8DFF", result.Profiles[0].Color);
        Assert.Equal("CORP", result.Profiles[1].Domain);
        Assert.True(result.Profiles[0].Enabled);
        Assert.True(result.Profiles[0].PerfColorDepth16);
        Assert.True(result.Profiles[0].PerfDisableBitmapCache);
        Assert.True(result.Profiles[0].PerfDisableVisualEffects);
        Assert.True(result.Profiles[0].PerfDisableRedirection);
        Assert.False(result.Profiles[1].PerfColorDepth16);
        Assert.False(result.Profiles[1].PerfDisableBitmapCache);
        Assert.False(result.Profiles[1].PerfDisableVisualEffects);
        Assert.False(result.Profiles[1].PerfDisableRedirection);
        var template = ConnectionTransfer.BuildTemplate();
        Assert.Contains("一键省内存", template);
        Assert.Contains("16位颜色深度", template);
        Assert.Contains("关闭位图缓存", template);
        Assert.Contains("关闭远程视觉特效", template);
        Assert.Contains("关闭外设重定向", template);
        Assert.All(result.Profiles, p => Assert.Null(p.Validate()));
    }

    [Fact]
    public void Export_Default_Excludes_Passwords_And_RoundTrips_Fields()
    {
        var profiles = new List<ConnectionProfile>
        {
            new()
            {
                DisplayName = "研发, 主机 \"A\"", Host = "10.0.0.5", Port = 3390, UserName = "dev", Domain = "LAB",
                Password = "TopSecret!123", DesktopWidth = 2560, DesktopHeight = 1440, Color = "#10B981",
                Group = "研发", Notes = "第一行\n第二行", Enabled = false,
                PerfColorDepth16 = true, PerfDisableBitmapCache = true, PerfDisableVisualEffects = false, PerfDisableRedirection = true,
            },
            new() { DisplayName = "备用", Host = "backup.example.com", Password = "another-secret" },
        };

        var csv = ConnectionTransfer.Export(profiles);
        Assert.DoesNotContain("TopSecret!123", csv);
        Assert.DoesNotContain("another-secret", csv);
        Assert.Contains("否", csv);

        var parsed = ConnectionTransfer.Parse(csv);
        Assert.Empty(parsed.Errors);
        Assert.Equal(2, parsed.Profiles.Count);
        var first = parsed.Profiles[0];
        Assert.Equal("研发, 主机 \"A\"", first.DisplayName);
        Assert.Equal("10.0.0.5", first.Host);
        Assert.Equal(3390, first.Port);
        Assert.Equal("dev", first.UserName);
        Assert.Equal("LAB", first.Domain);
        Assert.Equal("", first.Password);
        Assert.Equal(2560, first.DesktopWidth);
        Assert.Equal(1440, first.DesktopHeight);
        Assert.Equal("#10B981", first.Color);
        Assert.Equal("研发", first.Group);
        Assert.Equal("第一行\n第二行", first.Notes);
        Assert.False(first.Enabled);
        Assert.True(first.PerfColorDepth16);
        Assert.True(first.PerfDisableBitmapCache);
        Assert.False(first.PerfDisableVisualEffects);
        Assert.True(first.PerfDisableRedirection);
        Assert.True(parsed.Profiles[1].Enabled);
        Assert.Equal("backup.example.com", parsed.Profiles[1].Host);
        Assert.True(parsed.Profiles[1].PerfDisableVisualEffects); // 默认关闭远程视觉特效
    }

    [Fact]
    public void Encrypted_Backup_RoundTrips_Passwords_With_Backup_Passphrase()
    {
        var profiles = new List<ConnectionProfile>
        {
            new()
            {
                DisplayName = "生产", Host = "10.1.1.1", Port = 3390, UserName = "admin", Domain = "CORP",
                Password = "S3cret!Pass", DesktopWidth = 1920, DesktopHeight = 1080,
                Notes = "上午 9:00 发布\n下午 3:00 巡检, 含逗号",
            },
            new() { DisplayName = "无密码", Host = "10.1.1.2", UserName = "guest", Password = "" },
        };
        const string backupPassphrase = "Backup#Pass123";

        var csv = ConnectionTransfer.ExportEncryptedBackup(profiles, backupPassphrase);
        Assert.True(ConnectionTransfer.IsEncryptedBackup(csv));
        Assert.Contains("# RDP-MANAGER-BACKUP v1", csv);
        Assert.DoesNotContain("S3cret!Pass", csv);
        Assert.Contains("ENC1:", csv);

        var parsed = ConnectionTransfer.Parse(csv, backupPassphrase);
        Assert.Empty(parsed.Errors);
        Assert.True(parsed.IsEncryptedBackup);
        Assert.Equal(2, parsed.Profiles.Count);
        Assert.Equal("S3cret!Pass", parsed.Profiles[0].Password);
        Assert.Equal("", parsed.Profiles[1].Password);
        Assert.Equal("CORP", parsed.Profiles[0].Domain);
        Assert.Equal(3390, parsed.Profiles[0].Port);
        Assert.Equal("上午 9:00 发布\n下午 3:00 巡检, 含逗号", parsed.Profiles[0].Notes);
    }

    [Fact]
    public void Encrypted_Backup_Requires_Correct_Backup_Passphrase()
    {
        var profiles = new List<ConnectionProfile>
        {
            new() { DisplayName = "生产", Host = "10.1.1.1", UserName = "admin", Password = "S3cret!Pass" },
        };
        const string backupPassphrase = "Backup#Pass123";
        var csv = ConnectionTransfer.ExportEncryptedBackup(profiles, backupPassphrase);

        var missing = ConnectionTransfer.Parse(csv);
        Assert.True(missing.IsEncryptedBackup);
        Assert.True(missing.NeedsBackupPassphrase);
        Assert.Empty(missing.Profiles);
        Assert.Contains(missing.Errors, e => e.Contains("备份密码"));

        var wrong = ConnectionTransfer.Parse(csv, "Wrong#Pass123");
        Assert.True(wrong.IsEncryptedBackup);
        Assert.True(wrong.BackupPassphraseInvalid);
        Assert.Empty(wrong.Profiles);
        Assert.Contains(wrong.Errors, e => e.Contains("备份密码错误"));

        // 明文模板仍可正常导入，不受加密备份逻辑影响
        var template = ConnectionTransfer.Parse(ConnectionTransfer.BuildTemplate());
        Assert.False(template.IsEncryptedBackup);
        Assert.Equal(2, template.Profiles.Count);
        Assert.Empty(template.Errors);
    }

    [Fact]
    public void Encrypted_Backup_Detects_Tampered_Ciphertext_And_Modified_Row_Identity()
    {
        var profiles = new List<ConnectionProfile>
        {
            new() { DisplayName = "生产", Host = "10.1.1.1", UserName = "admin", Password = "S3cret!Pass" },
        };
        const string backupPassphrase = "Backup#Pass123";
        var csv = ConnectionTransfer.ExportEncryptedBackup(profiles, backupPassphrase);

        // 修改密码密文中的一个字符 → 该行跳过并报错
        var markerIndex = csv.IndexOf("ENC1:", StringComparison.Ordinal);
        Assert.True(markerIndex >= 0);
        var cellStart = markerIndex + "ENC1:".Length;
        var originalChar = csv[cellStart];
        var replacement = originalChar == 'A' ? 'B' : 'A';
        var tampered = csv[..cellStart] + replacement + csv[(cellStart + 1)..];
        var tamperedResult = ConnectionTransfer.Parse(tampered, backupPassphrase);
        Assert.Empty(tamperedResult.Profiles);
        Assert.Contains(tamperedResult.Errors, e => e.Contains("密码密文无法解密"));

        // 修改备份行中的主机地址 → 与密文 AAD 不一致，该行跳过并报错
        var modifiedHost = csv.Replace("10.1.1.1", "10.1.1.9", StringComparison.Ordinal);
        var modifiedResult = ConnectionTransfer.Parse(modifiedHost, backupPassphrase);
        Assert.Empty(modifiedResult.Profiles);
        Assert.Contains(modifiedResult.Errors, e => e.Contains("密码密文无法解密"));
    }

    [Fact]
    public void Encrypted_Backup_Rejects_Short_Backup_Passphrase_On_Export()
    {
        var profiles = new[] { new ConnectionProfile { Host = "10.1.1.1", Password = "secret" } };
        Assert.NotNull(ConnectionTransfer.ValidateBackupPassphrase(""));
        Assert.NotNull(ConnectionTransfer.ValidateBackupPassphrase("short"));
        Assert.Null(ConnectionTransfer.ValidateBackupPassphrase("Backup#Pass123"));
        Assert.Throws<ArgumentException>(() => ConnectionTransfer.ExportEncryptedBackup(profiles, "short"));
    }

    [Fact]
    public void Encrypted_Backup_Can_Be_Decrypted_Before_Dedupe()
    {
        var existing = new List<ConnectionProfile>
        {
            new() { DisplayName = "生产", Host = "10.1.1.1", UserName = "admin", Password = "S3cret!Pass" },
        };
        const string backupPassphrase = "Backup#Pass123";
        var csv = ConnectionTransfer.ExportEncryptedBackup(existing, backupPassphrase);
        var parsed = ConnectionTransfer.Parse(csv, backupPassphrase);
        Assert.Empty(parsed.Errors);
        var split = ConnectionTransfer.SplitDuplicates(parsed.Profiles, existing);
        Assert.Empty(split.NewProfiles);
        Assert.Single(split.Duplicates);
    }

    [Fact]
    public void Parse_Skips_Blank_And_Comment_Rows_And_Reports_Bad_Rows()
    {
        var csv = string.Join("\r\n", new[]
        {
            "名称,主机,端口,用户名,域,密码,分辨率,颜色,分组,备注,启用",
            "正常主机,10.0.0.1,3389,user,,,1920x1080,,,,",
            "",
            "# 这是注释行",
            "缺主机,,3389,,,,,,,,否",
            "坏端口,10.0.0.2,99999,,,,,,,,是",
            "坏分辨率,10.0.0.3,3389,,,,abc,,,,",
        });

        var result = ConnectionTransfer.Parse(csv);
        Assert.Equal(2, result.Profiles.Count);
        Assert.Equal("正常主机", result.Profiles[0].DisplayName);
        Assert.Equal("坏分辨率", result.Profiles[1].DisplayName);
        Assert.Equal(1280, result.Profiles[1].DesktopWidth);
        Assert.Equal(800, result.Profiles[1].DesktopHeight);
        Assert.Equal(3, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.Contains("缺主机") || e.Contains("主机为空"));
        Assert.Contains(result.Errors, e => e.Contains("端口"));
        Assert.Contains(result.Errors, e => e.Contains("分辨率"));
    }

    [Fact]
    public void Parse_Without_Host_Column_Returns_Error()
    {
        var result = ConnectionTransfer.Parse("名称,端口\r\n电脑A,3389\r\n");
        Assert.Empty(result.Profiles);
        Assert.Single(result.Errors);
        Assert.Contains("主机", result.Errors[0]);
    }

    [Fact]
    public void Parse_Accepts_English_Headers_And_Resolution_Variants()
    {
        var csv = "Name,Host,Port,Username,Resolution,Enabled\r\nRD-01,10.2.2.2,3389,ops,1600×900,no\r\nRD-02,10.2.2.3,3389,ops,1366 * 768,yes\r\n";
        var result = ConnectionTransfer.Parse(csv);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Profiles.Count);
        Assert.Equal("RD-01", result.Profiles[0].DisplayName);
        Assert.Equal(3389, result.Profiles[0].Port);
        Assert.Equal(1600, result.Profiles[0].DesktopWidth);
        Assert.Equal(900, result.Profiles[0].DesktopHeight);
        Assert.False(result.Profiles[0].Enabled);
        Assert.Equal(1366, result.Profiles[1].DesktopWidth);
        Assert.Equal(768, result.Profiles[1].DesktopHeight);
        Assert.True(result.Profiles[1].Enabled);
    }

    [Fact]
    public void Parse_OneClickLowMemory_Toggles_All_Four_Perf_Flags()
    {
        var csv = string.Join(CRLF, new[]
        {
            "名称,主机,一键省内存",
            "省内存主机,10.0.0.1,是",
            "默认画质主机,10.0.0.2,否",
        });

        var result = ConnectionTransfer.Parse(csv);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Profiles.Count);
        var low = result.Profiles[0];
        Assert.True(low.PerfColorDepth16);
        Assert.True(low.PerfDisableBitmapCache);
        Assert.True(low.PerfDisableVisualEffects);
        Assert.True(low.PerfDisableRedirection);
        var high = result.Profiles[1];
        Assert.False(high.PerfColorDepth16);
        Assert.False(high.PerfDisableBitmapCache);
        Assert.False(high.PerfDisableVisualEffects);
        Assert.False(high.PerfDisableRedirection);
    }

    [Fact]
    public void Parse_PerItem_Perf_Columns_Override_OneClick()
    {
        var csv = string.Join(CRLF, new[]
        {
            "名称,主机,一键省内存,16位颜色深度,关闭位图缓存,关闭远程视觉特效,关闭外设重定向",
            "混合设置,10.0.0.1,是,否,,否,",
        });

        var result = ConnectionTransfer.Parse(csv);
        Assert.Empty(result.Errors);
        var p = Assert.Single(result.Profiles);
        Assert.False(p.PerfColorDepth16);          // 单项明确写“否”优先
        Assert.True(p.PerfDisableBitmapCache);     // 单项留空 → 跟随“一键省内存=是”
        Assert.False(p.PerfDisableVisualEffects);  // 单项明确写“否”优先
        Assert.True(p.PerfDisableRedirection);     // 单项留空 → 跟随“一键省内存=是”
    }

    [Fact]
    public void Parse_Color_Accepts_Preset_Names_And_Hex_Shorthands()
    {
        var csv = string.Join(CRLF, new[]
        {
            "名称,主机,颜色",
            "蓝,10.0.0.1,蓝",
            "绿,10.0.0.2,绿色",
            "青,10.0.0.3,06b6d4",
            "红,10.0.0.4,#ef4444",
            "英文,10.0.0.5,purple",
        });

        var result = ConnectionTransfer.Parse(csv);
        Assert.Empty(result.Errors);
        Assert.Equal("#4C8DFF", result.Profiles[0].Color);
        Assert.Equal("#10B981", result.Profiles[1].Color);
        Assert.Equal("#06B6D4", result.Profiles[2].Color);
        Assert.Equal("#EF4444", result.Profiles[3].Color);
        Assert.Equal("#8B5CF6", result.Profiles[4].Color);
    }

    [Fact]
    public void Parse_Legacy_Csv_Without_Perf_Columns_Keeps_Profile_Defaults()
    {
        var csv = "名称,主机,端口,用户名,域,密码,分辨率,颜色,分组,备注,启用\r\n旧表格,10.0.0.1,3389,user,,,1280x800,蓝,,,是\r\n";
        var result = ConnectionTransfer.Parse(csv);
        Assert.Empty(result.Errors);
        var p = Assert.Single(result.Profiles);
        Assert.False(p.PerfColorDepth16);
        Assert.False(p.PerfDisableBitmapCache);
        Assert.True(p.PerfDisableVisualEffects); // 新连接默认
        Assert.False(p.PerfDisableRedirection);
        Assert.Equal("#4C8DFF", p.Color);
    }

    [Fact]
    public void Parse_Invalid_Perf_Toggle_Reports_Warning_But_Keeps_Row()
    {
        var csv = "名称,主机,16位颜色深度\r\n主机A,10.0.0.1,大概\r\n";
        var result = ConnectionTransfer.Parse(csv);
        var p = Assert.Single(result.Profiles);
        Assert.False(p.PerfColorDepth16);
        Assert.Contains(result.Errors, e => e.Contains("16位颜色深度") && e.Contains("无法识别"));
    }

    [Fact]
    public void Export_OneClick_Column_Reflects_Whether_All_Four_Are_Enabled()
    {
        var allOn = new ConnectionProfile
        {
            Host = "10.0.0.1", PerfColorDepth16 = true, PerfDisableBitmapCache = true,
            PerfDisableVisualEffects = true, PerfDisableRedirection = true,
        };
        var partial = new ConnectionProfile
        {
            Host = "10.0.0.2", PerfColorDepth16 = true, PerfDisableBitmapCache = false,
            PerfDisableVisualEffects = true, PerfDisableRedirection = false,
        };

        var csv = ConnectionTransfer.Export(new[] { allOn, partial });
        var rows = csv.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        var header = rows[0].Split(',');
        var idx = Array.IndexOf(header, "一键省内存");
        Assert.True(idx >= 0);
        Assert.Equal("是", rows[1].Split(',')[idx]);
        Assert.Equal("否", rows[2].Split(',')[idx]);
    }

    [Fact]
    public void Export_Filename_Contains_Date_And_Time_To_Seconds()
    {
        var name = ConnectionTransfer.SuggestExportFileName(new DateTime(2026, 12, 27, 15, 30, 45));
        Assert.Equal("rdp-connections-20261227-153045.csv", name);
        Assert.EndsWith(".csv", name);
        Assert.DoesNotContain(":", name); // Windows 文件名不能含冒号
    }

    private static ConnectionProfile SampleProfile() => new()
    {
        DisplayName = "办公电脑",
        Host = "192.168.1.10",
        Port = 3389,
        UserName = "tim",
        Domain = "CORP",
        Password = "P@ss1234",
        DesktopWidth = 1920,
        DesktopHeight = 1080,
        Color = "#4C8DFF",
        Group = "办公",
        Notes = "备注",
        Enabled = true,
    };

    [Fact]
    public void AreSameEntry_Compares_All_Csv_Fields()
    {
        var existing = SampleProfile();
        Assert.True(ConnectionTransfer.AreSameEntry(existing, SampleProfile()));

        // 同一台主机的 16 位色/关闭位图缓存等每主机性能选项与 Id 不参与比较
        var withPerf = SampleProfile();
        withPerf.PerfColorDepth16 = true;
        withPerf.PerfDisableBitmapCache = true;
        withPerf.PerfDisableVisualEffects = false;
        Assert.True(ConnectionTransfer.AreSameEntry(existing, withPerf));

        var mutations = new Action<ConnectionProfile>[]
        {
            x => x.DisplayName = "办公电脑2",
            x => x.Host = "192.168.1.11",
            x => x.Port = 3390,
            x => x.UserName = "other",
            x => x.Domain = "OTHER",
            x => x.Password = "Different#1",
            x => x.DesktopWidth = 1280,
            x => x.DesktopHeight = 800,
            x => x.Color = "#FF5C5C",
            x => x.Group = "测试",
            x => x.Notes = "新备注",
            x => x.Enabled = false,
        };

        foreach (var mutate in mutations)
        {
            var incoming = SampleProfile();
            mutate(incoming);
            Assert.False(ConnectionTransfer.AreSameEntry(existing, incoming));
        }
    }

    [Fact]
    public void AreSameEntry_Treats_Empty_Incoming_Password_And_Color_As_Unspecified()
    {
        var existing = SampleProfile();

        // 导出不含密码的 CSV 再导入：密码列为空 → 仍识别为同一条
        var noPassword = SampleProfile();
        noPassword.Password = "";
        Assert.True(ConnectionTransfer.AreSameEntry(existing, noPassword));

        // 颜色列为空同样视为未指定
        var noColor = SampleProfile();
        noColor.Color = "";
        Assert.True(ConnectionTransfer.AreSameEntry(existing, noColor));

        // 填了密码 / 颜色则必须一致
        var samePassword = SampleProfile();
        Assert.True(ConnectionTransfer.AreSameEntry(existing, samePassword));
    }

    [Fact]
    public void AreSameEntry_Ignores_Case_For_Host_User_Domain_Color_Only()
    {
        var alt = SampleProfile();
        alt.DisplayName = "Office";
        alt.Host = "server.example.com";
        var altCase = SampleProfile();
        altCase.DisplayName = "Office";
        altCase.Host = "SERVER.EXAMPLE.COM";
        altCase.UserName = "TIM";
        altCase.Domain = "corp";
        altCase.Color = "#4c8dff";
        Assert.True(ConnectionTransfer.AreSameEntry(alt, altCase));

        var latinLower = SampleProfile();
        latinLower.DisplayName = "office"; // 其余文本区分大小写
        latinLower.Host = "server.example.com";
        Assert.False(ConnectionTransfer.AreSameEntry(alt, latinLower));
    }

    private const string CRLF = "\r\n";

    [Fact]
    public void SplitDuplicates_Skips_Existing_And_Imports_Only_New_Entries()
    {
        var existing = new List<ConnectionProfile> { SampleProfile() };
        var csv = ConnectionTransfer.Export(existing);
        // 追加一条真正不同的新条目
        csv += "新服务器,192.168.1.20,3389,tim,,,1280x800,#22C55E,测试,,是" + CRLF;

        var parsed = ConnectionTransfer.Parse(csv);
        Assert.Empty(parsed.Errors);
        Assert.Equal(2, parsed.Profiles.Count);

        var split = ConnectionTransfer.SplitDuplicates(parsed.Profiles, existing);
        Assert.Single(split.Duplicates);
        Assert.Equal("办公电脑", split.Duplicates[0].DisplayName);
        Assert.Single(split.NewProfiles);
        Assert.Equal("192.168.1.20", split.NewProfiles[0].Host);
        Assert.Equal("新服务器", split.NewProfiles[0].DisplayName);
    }

    [Fact]
    public void SplitDuplicates_Skips_Repeated_Rows_Inside_The_Same_Csv()
    {
        var csv = string.Join(CRLF, new[]
        {
            "名称,主机,端口,用户名,域,密码,分辨率,颜色,分组,备注,启用",
            "电脑A,10.0.0.1,3389,ops,,,1920x1080,,,,",
            "电脑A,10.0.0.1,3389,ops,,,1920x1080,,,,",
            "电脑A,10.0.0.1,3389,admin,,,1920x1080,,,,",
        }) + CRLF;

        var parsed = ConnectionTransfer.Parse(csv);
        Assert.Empty(parsed.Errors);
        var split = ConnectionTransfer.SplitDuplicates(parsed.Profiles, Array.Empty<ConnectionProfile>());
        Assert.Equal(2, split.NewProfiles.Count);
        Assert.Single(split.Duplicates);
        Assert.Equal("ops", split.NewProfiles[0].UserName);
        Assert.Equal("admin", split.NewProfiles[1].UserName);
    }
}

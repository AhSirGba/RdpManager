using RdpManager.Core.Models;
using RdpManager.Core.Rdp;

namespace RdpManager.Tests;

public sealed class RdpFileCodecTests
{
    private const string Sample = "screen mode id:i:1\n"
        + "use multimon:i:0\n"
        + "desktopwidth:i:1920\n"
        + "desktopheight:i:1080\n"
        + "session bpp:i:32\n"
        + "full address:s:192.168.10.20:3390\n"
        + "prompt for credentials:i:0\n"
        + "administrative session:i:1\n"
        + "autologon:i:1\n"
        + "username:s:CORP\\alice\n"
        + "audiomode:i:2\n"
        + "redirectclipboard:i:0\n"
        + "redirectdrives:i:1\n"
        + "redirectprinters:i:1\n"
        + "redirectsmartcards:i:1\n"
        + "autoreconnection enabled:i:0\n";

    [Fact]
    public void Import_Parses_Typical_Rdp_File()
    {
        var p = RdpFileCodec.Import(Sample, "测试机");

        Assert.Equal("192.168.10.20", p.Host);
        Assert.Equal(3390, p.Port);
        Assert.Equal("alice", p.UserName);
        Assert.Equal("CORP", p.Domain);
        Assert.Equal("测试机", p.DisplayName);
        Assert.Equal(1920, p.DesktopWidth);
        Assert.Equal(1080, p.DesktopHeight);
        Assert.False(p.RedirectClipboard);
        Assert.True(p.RedirectDrives);
        Assert.True(p.RedirectPrinters);
        Assert.True(p.RedirectSmartCards);
        Assert.False(p.RedirectAudio);
        Assert.False(p.EnableAutoReconnect);
        Assert.True(p.ConnectToAdministerServer);
        Assert.Null(p.Validate());
    }

    [Fact]
    public void Import_Defaults_When_Keys_Missing()
    {
        var p = RdpFileCodec.Import("full address:s:rdp.example.com\n", null);
        Assert.Equal("rdp.example.com", p.Host);
        Assert.Equal(3389, p.Port);
        Assert.Equal("rdp.example.com", p.DisplayName);
        Assert.True(p.RedirectClipboard);
        Assert.True(p.RedirectAudio);
        Assert.Equal(1280, p.DesktopWidth);
        Assert.Equal(800, p.DesktopHeight);
    }

    [Fact]
    public void SplitHostPort_Handles_IPv6_And_Defaults()
    {
        var (h6, p6) = RdpFileCodec.SplitHostPort("[fe80::1]:3391");
        Assert.Equal("fe80::1", h6);
        Assert.Equal(3391, p6);

        var (h, p) = RdpFileCodec.SplitHostPort("host.local");
        Assert.Equal("host.local", h);
        Assert.Equal(3389, p);

        var profile = RdpFileCodec.Import("full address:s:host.local\ndomain:s:MYDOM\nusername:s:bob\n");
        Assert.Equal("MYDOM", profile.Domain);
        Assert.Equal("bob", profile.UserName);
    }

    [Fact]
    public void Export_Then_Import_RoundTrips_Options()
    {
        var original = new ConnectionProfile
        {
            DisplayName = "生产环境",
            Host = "10.1.2.3",
            Port = 3399,
            UserName = "admin",
            Domain = "LAB",
            AutoLogon = false,
            RedirectClipboard = false,
            RedirectAudio = false,
            RedirectDrives = true,
            RedirectPrinters = true,
            RedirectSmartCards = true,
            EnableAutoReconnect = false,
            ConnectToAdministerServer = true,
            DesktopWidth = 1600,
            DesktopHeight = 900,
        };

        var text = RdpFileCodec.Export(original);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);

        var parsed = RdpFileCodec.Import(text, original.DisplayName);
        Assert.Equal(original.Host, parsed.Host);
        Assert.Equal(original.Port, parsed.Port);
        Assert.Equal(original.UserName, parsed.UserName);
        Assert.Equal(original.Domain, parsed.Domain);
        Assert.Equal(original.DisplayName, parsed.DisplayName);
        Assert.Equal(original.AutoLogon, parsed.AutoLogon);
        Assert.Equal(original.RedirectClipboard, parsed.RedirectClipboard);
        Assert.Equal(original.RedirectAudio, parsed.RedirectAudio);
        Assert.Equal(original.RedirectDrives, parsed.RedirectDrives);
        Assert.Equal(original.RedirectPrinters, parsed.RedirectPrinters);
        Assert.Equal(original.RedirectSmartCards, parsed.RedirectSmartCards);
        Assert.Equal(original.EnableAutoReconnect, parsed.EnableAutoReconnect);
        Assert.Equal(original.ConnectToAdministerServer, parsed.ConnectToAdministerServer);
        Assert.Equal(original.DesktopWidth, parsed.DesktopWidth);
        Assert.Equal(original.DesktopHeight, parsed.DesktopHeight);
        Assert.Equal("", parsed.Password);
    }

    [Fact]
    public void Import_Empty_Content_Returns_Empty_Host()
    {
        var p = RdpFileCodec.Import("");
        Assert.Equal("", p.Host);
        Assert.NotNull(p.Validate());
    }

    [Fact]
    public void IsSameHostEndpoint_Compares_Host_CaseInsensitively_And_Port()
    {
        var a = new ConnectionProfile { Host = "Server.Example.com", Port = 3389, UserName = "alice", DisplayName = "A" };
        var sameHostOnly = new ConnectionProfile { Host = " server.example.com ", Port = 3389, UserName = "bob", DisplayName = "B" };
        var otherPort = new ConnectionProfile { Host = "server.example.com", Port = 3390 };

        Assert.True(RdpFileCodec.IsSameHostEndpoint(a, sameHostOnly));
        Assert.False(RdpFileCodec.IsSameHostEndpoint(a, otherPort));
    }

    [Fact]
    public void SplitHostDuplicates_Skips_Existing_And_Repeated_Imports()
    {
        var existing = new[]
        {
            new ConnectionProfile { DisplayName = "已有", Host = "10.0.0.1", Port = 3389 },
        };
        var incoming = new[]
        {
            new ConnectionProfile { DisplayName = "新名字", Host = "10.0.0.1", Port = 3389 },
            new ConnectionProfile { DisplayName = "另一端口", Host = "10.0.0.1", Port = 3390 },
            new ConnectionProfile { DisplayName = "本批重复", Host = "10.0.0.1", Port = 3390 },
            new ConnectionProfile { DisplayName = "全新", Host = "10.0.0.2", Port = 3389 },
        };

        var split = RdpFileCodec.SplitHostDuplicates(incoming, existing);

        Assert.Equal(2, split.NewProfiles.Count);
        Assert.Equal("另一端口", split.NewProfiles[0].DisplayName);
        Assert.Equal("全新", split.NewProfiles[1].DisplayName);
        Assert.Equal(2, split.Duplicates.Count);
        Assert.Equal("新名字", split.Duplicates[0].DisplayName);
        Assert.Equal("本批重复", split.Duplicates[1].DisplayName);
    }
}

using System.Diagnostics;
using System.Windows.Forms;

namespace RdpManager.App.Rdp;

/// <summary>
/// POC 冒烟测试：在无真实 RDP 服务器的情况下验证三件事：
/// 1) MsRdpClient ActiveX 能在 .NET 8 WinForms/WPF 进程中被创建；
/// 2) 事件 sink 能收到 ActiveX 事件回调（OnConnecting / OnDisconnected / OnFatalError）；
/// 3) 两个会话实例可同时存在，切换显示/隐藏（即切换标签）时不会重建控件实例（不重连）。
/// 用法：RdpManager.exe --smoke-ax
/// </summary>
internal static class AxSmokeTest
{
    public static int Run()
    {
        using var form = new SmokeForm();
        form.Show();
        Application.Run(form);
        return form.ExitCode;
    }
}

internal sealed class SmokeForm : Form
{
    private readonly Panel _host = new() { Dock = DockStyle.Fill };
    private readonly List<AxMsRdpClient> _clients = new();
    private readonly List<string> _log = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private const int TimeoutSec = 30;

    private bool _started;
    private bool _switched;
    private bool _switchIdentityOk = true;
    private readonly List<string> _terminal = new();

    public int ExitCode { get; private set; } = 1;

    public SmokeForm()
    {
        Text = "AxSmokeTest";
        Width = 900;
        Height = 600;
        ShowInTaskbar = false;
        Controls.Add(_host);

        Shown += (_, _) => Start();
        _timer.Tick += (_, _) => Check();
    }

    private void Log(string msg)
    {
        var line = $"[{_sw.Elapsed.TotalSeconds,5:F1}s] {msg}";
        _log.Add(line);
        Console.WriteLine(line);
        Debug.WriteLine(line);
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rdpmanager-smoke.log"),
                line + Environment.NewLine);
        }
        catch
        {
            // 日志写入失败不影响测试
        }
    }

    private void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        try
        {
            _sw.Restart();
            Log("creating ActiveX hosts...");
            for (var i = 0; i < 2; i++)
            {
                var client = new AxMsRdpClient { Dock = DockStyle.Fill };
                var index = i;
                client.Connecting += (_, _) => Log($"session-{index + 1}: OnConnecting");
                client.Connected += (_, _) => Log($"session-{index + 1}: OnConnected");
                client.Disconnected += (_, reason) =>
                {
                    Log($"session-{index + 1}: OnDisconnected reason={reason}");
                    _terminal.Add($"{index}:disconnected:{reason}");
                };
                client.FatalError += (_, code) =>
                {
                    Log($"session-{index + 1}: OnFatalError code={code}");
                    _terminal.Add($"{index}:fatal:{code}");
                };
                client.Warning += (_, code) => Log($"session-{index + 1}: OnWarning code={code}");
                client.LogonError += (_, code) => Log($"session-{index + 1}: OnLogonError code={code}");
                client.AuthenticationWarningDisplayed += (_, _) => Log($"session-{index + 1}: OnAuthenticationWarningDisplayed");

                _host.Controls.Add(client);
                // 关键：所有会话控件都保持 Visible=true 并常驻同一容器，切换标签 = BringToFront（仅改变 Z 序），
                // 不销毁、不重建 OCX，因此切换零重连。必须先加入已创建句柄的父容器，再 CreateControl 才会真正创建控件窗口。
                client.CreateControl();
                _clients.Add(client);
            }

            Log($"handles created: {_clients.Count(c => c.IsHandleCreated)}, ocx alive: {_clients.Count(c => c.HasOcx)}, " +
                $"sink errors: [{string.Join(" | ", _clients.Select(c => c.SinkError?.Message ?? "none"))}]");
            for (var i = 0; i < _clients.Count; i++)
            {
                var idx = i;
                _clients[i].Configure(new RdpSessionSpec
                {
                    Host = "127.0.0.1",
                    Port = 33989 + idx,      // 本机未监听端口 → 预期连接失败并触发事件
                    UserName = "smoke",
                    Password = "not-a-real-password",
                    DesktopWidth = 1024,
                    DesktopHeight = 768,
                });
                Log($"session-{idx + 1}: configured. connecting...");
                _clients[idx].ConnectRdp();
            }

            _sw.Restart();
            _timer.Start();
        }
        catch (Exception ex)
        {
            Log("EXCEPTION during start: " + ex);
            Finish(2);
        }
    }

    private void Check()
    {
        try
        {
            // 1 秒后切换 Z 序（等价于切换标签），验证同一 OCX 实例没有被重建
            if (!_switched && _sw.Elapsed.TotalSeconds > 1.0)
            {
                _switched = true;
                var c0 = _clients[0].Client;
                var c1 = _clients[1].Client;
                _clients[0].SendToBack();
                _clients[1].BringToFront();
                Application.DoEvents();
                var c1After = _clients[1].Client;
                _clients[1].SendToBack();
                _clients[0].BringToFront();
                Application.DoEvents();
                var c0After = _clients[0].Client;
                _switchIdentityOk = ReferenceEquals(c0, c0After) && ReferenceEquals(c1, c1After);
                Log($"switch Z-order: ocx identity kept = {_switchIdentityOk}; " +
                    $"session-1.Connected={_clients[0].Client.Connected}, session-2.Connected={_clients[1].Client.Connected}");
            }

            if (_terminal.Count >= 2)
            {
                Log("both sessions reached a terminal state");
                Finish(Verify() ? 0 : 3);
                return;
            }

            if (_sw.Elapsed.TotalSeconds > TimeoutSec)
            {
                Log($"timeout; terminal events: [{string.Join(", ", _terminal)}]");
                Finish(4);
                return;
            }

            // 超时后仍停留在“已连接”状态会由 OnConnected 覆盖，这里不做处理
        }
        catch (Exception ex)
        {
            Log("EXCEPTION during check: " + ex);
            Finish(5);
        }
    }

    private bool Verify()
    {
        var hasOcx = _clients.All(c => c.HasOcx);
        var sinkOk = _clients.All(c => c.SinkError is null);
        Log($"VERIFY hasOcx={hasOcx} sinkOk={sinkOk} (sinkError={(sinkOk ? "none" : _clients.Select(c => c.SinkError?.Message).FirstOrDefault(m => m is not null))}) " +
            $"switchIdentityOk={_switchIdentityOk} terminal=[{string.Join(", ", _terminal)}]");
        return hasOcx && sinkOk && _switchIdentityOk && _terminal.Count >= 2;
    }

    private void Finish(int code)
    {
        _timer.Stop();
        ExitCode = code;
        Close();
    }
}
